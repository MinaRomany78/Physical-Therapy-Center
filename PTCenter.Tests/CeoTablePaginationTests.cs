using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PTCenter.Application.Contracts.Billing;
using PTCenter.Domain.Entities;
using PTCenter.Domain.Entities.Enums;
using PTCenter.Infrastructure.Persistence;
using PTCenter.Infrastructure.Services;
using Xunit;

namespace PTCenter.Tests;

// Every test uses BookingTestHost's disposable database, never the configured clinic database.
public static class CeoTableFixture
{
    public static async Task SeedAsync(BookingTestHost host)
    {
        await InsuranceMonthFixture.SeedAsync(host);
        using var scope=host.Services.CreateScope();
        var db=scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var doctorRole=await db.Roles.SingleAsync(r=>r.Name=="Doctor");
        var agreement=await db.TreatmentCourseAgreements.FirstAsync(a=>a.PatientId==1 && a.InsuranceCompanyId==1);
        agreement.CoveredSessions=100;agreement.PrescribedSessions=100;agreement.TotalAmount=10000;
        var plan=await db.TreatmentPlans.FindAsync(agreement.TreatmentPlanId);plan!.NumberOfSessions=100;
        var delivered=ClinicCalendar.DayStart(new(2026,10,2)).AddHours(10);
        for(var i=1;i<=55;i++)
        {
            db.InsuranceCompanies.Add(new(){Name=$"Table company {i:000}",Hotline="19333",IsActive=i%2==0});
            var user=new ApplicationUser{Id=$"table-staff-{i:000}",UserName=$"table.staff.{i:000}",FullName=$"Table clinician {i:000}",IsActive=i%2==0};
            db.Users.Add(user);db.UserRoles.Add(new(){UserId=user.Id,RoleId=doctorRole.Id});
            var session=new TreatmentPlanSession{TreatmentPlanId=agreement.TreatmentPlanId,SessionNumber=100+i,Status=SessionStatus.Completed};
            db.TreatmentPlanSessions.Add(session);
            await db.SaveChangesAsync();
            var invoice=new Invoice{PatientId=1,InvoiceNumber=$"TABLE-INV-{i:000}",CourseAgreementId=agreement.Id,TreatmentPlanSessionId=session.Id,DeliveredAt=delivered.AddMinutes(i),TotalAmount=100,PatientAmount=20,InsuranceAmount=80,Type=InvoiceType.Session};
            if(i%2==0)invoice.Payments=[new(){Amount=20,PaymentMethod=PaymentMethod.Cash,PayerType="Patient",Status=PaymentStatus.Paid,PaymentDate=delivered,IdempotencyKey=$"table-patient-{i:000}"}];
            db.Invoices.Add(invoice);
        }
        await db.SaveChangesAsync();
    }
}

public class CeoTablePaginationTests
{
    static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    static async Task<JsonElement> Read(HttpClient client,string path)
    {
        var response=await client.GetAsync(path);
        Assert.True(response.IsSuccessStatusCode,await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Json));
    }
    [Theory,InlineData(10),InlineData(25),InlineData(50)]
    public async Task Directory_pages_use_requested_sizes_real_totals_and_stable_order(int size)
    {
        using var host=new BookingTestHost();await CeoTableFixture.SeedAsync(host);
        using var client=host.CreateClient(new(){BaseAddress=new("https://localhost")});await ReceptionAccessFixture.LoginAsync(client,"Ceo");
        foreach(var path in new[]{"/api/InsuranceCompanies/Search?search=Table", "/api/ceo/staff?search=Table"})
        {
            var first=await Read(client,$"{path}&pageSize={size}&page=1");
            Assert.Equal(55,first.GetProperty("total").GetInt32());Assert.Equal(size,first.GetProperty("pageSize").GetInt32());
            Assert.Equal(size,first.GetProperty("items").GetArrayLength());
            var lastPage=(55+size-1)/size;
            var last=await Read(client,$"{path}&pageSize={size}&page={lastPage}");
            Assert.Equal(55,last.GetProperty("total").GetInt32());Assert.Equal(55-(lastPage-1)*size,last.GetProperty("items").GetArrayLength());
            var ids=first.GetProperty("items").EnumerateArray().Select(x=>x.GetProperty("id").ToString()).ToHashSet();
            Assert.DoesNotContain(last.GetProperty("items").EnumerateArray(),x=>ids.Contains(x.GetProperty("id").ToString()));
            var empty=await Read(client,$"{path}-no-match&pageSize={size}");Assert.Equal(0,empty.GetProperty("total").GetInt32());Assert.Equal(0,empty.GetProperty("items").GetArrayLength());
        }
    }
    [Theory,InlineData(10),InlineData(25),InlineData(50)]
    public async Task Delivered_invoice_pages_do_not_page_totals_or_change_the_saved_scope(int size)
    {
        using var host=new BookingTestHost();await CeoTableFixture.SeedAsync(host);
        using var client=host.CreateClient(new(){BaseAddress=new("https://localhost")});await ReceptionAccessFixture.LoginAsync(client,"Ceo");
        var path="/api/Finance/insurance/companies/1/patients/1/sessions?serviceMonth=2026-10";
        var first=await Read(client,$"{path}&pageSize={size}&page=1");var total=first.GetProperty("matchingInvoices").GetInt32();
        Assert.Equal(58,total);Assert.Equal(size,first.GetProperty("items").GetArrayLength());
        var last=await Read(client,$"{path}&pageSize={size}&page={(total+size-1)/size}");
        Assert.Equal(first.GetProperty("totals").GetRawText(),last.GetProperty("totals").GetRawText());
        Assert.Equal(total,last.GetProperty("matchingInvoices").GetInt32());
        var company=await Read(client,$"/api/Finance/insurance/companies?serviceMonth=2026-10&pageSize={size}");
        Assert.Equal(size,company.GetProperty("pageSize").GetInt32());
        var account=await Read(client,$"/api/Finance/insurance/companies/1/account?serviceMonth=2026-10&pageSize={size}");
        Assert.Equal(size,account.GetProperty("pageSize").GetInt32());Assert.Equal(60,account.GetProperty("matchingInvoices").GetInt32());
    }
    [Fact]
    public async Task Financial_report_paging_retains_full_filtered_totals_and_disjoint_rows()
    {
        using var host=new BookingTestHost();await CeoTableFixture.SeedAsync(host);
        using var client=host.CreateClient(new(){BaseAddress=new("https://localhost")});await ReceptionAccessFixture.LoginAsync(client,"Ceo");
        foreach(var kind in new[]{"patient-collections","insurer-collections","patient-outstanding","insurer-receivables"})
        {
            var period=kind.EndsWith("collections")?"&from=2026-10-01&to=2026-10-31":"";
            var path=$"/api/ceo/reports/{kind}?pageSize=10{period}";
            var first=await Read(client,path);var total=first.GetProperty("total").GetInt32();
            Assert.InRange(first.GetProperty("items").GetArrayLength(),0,10);
            if(total>10){
                var next=await Read(client,path+"&page=2");
                Assert.Equal(total,next.GetProperty("total").GetInt32());
                Assert.Equal(first.GetProperty("totals").GetRawText(),next.GetProperty("totals").GetRawText());
                var ids=first.GetProperty("items").EnumerateArray().Select(x=>x.GetProperty("id").ToString()).ToHashSet();
                Assert.DoesNotContain(next.GetProperty("items").EnumerateArray(),x=>ids.Contains(x.GetProperty("id").ToString()));
            }
            var empty=await Read(client,path+"&search=No-matching-patient");
            Assert.Equal(0,empty.GetProperty("total").GetInt32());
        }
    }
    [Fact]
    public async Task Unsupported_sizes_and_non_administrative_reads_remain_rejected()
    {
        using var host=new BookingTestHost();await ReceptionAccessFixture.SeedAsync(host);
        using var client=host.CreateClient(new(){BaseAddress=new("https://localhost")});await ReceptionAccessFixture.LoginAsync(client,"Ceo");
        foreach(var path in new[]{"/api/ceo/staff", "/api/InsuranceCompanies/Search", "/api/Finance/insurance/companies", "/api/ceo/reports/patient-outstanding"})
            Assert.Equal(HttpStatusCode.BadRequest,(await client.GetAsync(path+"?pageSize=101")).StatusCode);
        await ReceptionAccessFixture.LoginAsync(client,"Doctor");
        Assert.Equal(HttpStatusCode.Forbidden,(await client.GetAsync("/api/ceo/staff?pageSize=10")).StatusCode);
    }
}

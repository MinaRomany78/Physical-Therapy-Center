"""Non-business negative checks. Creates only isolated fixtures under .tools, never resets data."""
import hashlib
import json
import os
import subprocess
import uuid
from pathlib import Path

root = Path(__file__).resolve().parents[2]
dll = root / "Tools/ClinicDemo/bin/Debug/net10.0/ClinicDemo.dll"
fixture = root / ".tools/demo-guard-fixtures" / uuid.uuid4().hex
(fixture / "PTCenter.Api").mkdir(parents=True)
dataset = fixture / ".demo/egyptian-clinic-v3-424242-20261222"
args = ["dotnet", str(dll), "seed", "--anchor", "2026-12-22", "--seed", "424242", "--patients", "120"]
results = []
environment = os.environ.copy()
environment["ASPNETCORE_ENVIRONMENT"] = "Production"
environment["DOTNET_ENVIRONMENT"] = "Production"
p = subprocess.run(args, cwd=fixture, env=environment, capture_output=True, text=True)
results.append(dict(id="GUARD-PRODUCTION", status="PASS" if p.returncode != 0 and not dataset.exists() and "refuses" in p.stderr else "FAIL",
                    detail="Production rejected before a data directory was created."))
dataset.mkdir(parents=True)
database = dataset / "clinic-demo.db"
database.write_bytes(b"Guard fixture owned by verify_guards.py; not a clinic database")
before = hashlib.sha256(database.read_bytes()).hexdigest()
environment["ASPNETCORE_ENVIRONMENT"] = "Development"
environment["DOTNET_ENVIRONMENT"] = "Development"
p = subprocess.run(args, cwd=fixture, env=environment, capture_output=True, text=True)
results.append(dict(id="GUARD-UNMARKED", status="PASS" if p.returncode != 0 and before == hashlib.sha256(database.read_bytes()).hexdigest() and not (dataset / "target.json").exists() and "without" in p.stderr else "FAIL",
                    detail="An existing unmarked file was refused and remained byte-for-byte unchanged; no marker or schema was added."))
# A mismatched marker is refused before the API host or a database connection is resolved.
marker = {"dataset": "another-dataset", "patients": 120, "database": str(database), "provider": "SQLite", "environment": "Development"}
(dataset / "target.json").write_text(json.dumps(marker), encoding="utf-8")
p = subprocess.run(args, cwd=fixture, env=environment, capture_output=True, text=True)
results.append(dict(id="GUARD-MARKER", status="PASS" if p.returncode != 0 and before == hashlib.sha256(database.read_bytes()).hexdigest() and "differ" in p.stderr else "FAIL",
                    detail="Mismatched marker rejected with the existing file unchanged."))
(root / ".tools/business-demo-guards.json").write_text(json.dumps(results, indent=2), encoding="utf-8")
print(json.dumps(results))
raise SystemExit(1 if any(r["status"] != "PASS" for r in results) else 0)

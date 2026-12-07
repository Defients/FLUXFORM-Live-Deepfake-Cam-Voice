import json
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
DATA = json.loads((ROOT / "docs" / "sanctum" / "ARTIFACT_RIGHTS.json").read_text(encoding="utf-8"))
REQUIRED = {"id", "kind", "artifact", "license", "classification",
            "use_rights", "redistribution_rights", "commercial_rights",
            "public_core_eligible", "private_full_eligible", "replacement_qualification"}
VALID = set(DATA["classification_scale"])
errors = []
ids = set()
for row in DATA["artifacts"]:
    missing = REQUIRED - set(row)
    if missing:
        errors.append("%s missing %s" % (row.get("id", "<unknown>"), sorted(missing)))
    if row.get("classification") not in VALID:
        errors.append("%s invalid classification" % row.get("id"))
    if row.get("id") in ids:
        errors.append("duplicate artifact id " + str(row.get("id")))
    ids.add(row.get("id"))
    if row.get("classification") == "PERMISSION_REQUIRED" and row.get("public_core_eligible") is not False:
        errors.append("permission-required artifact marked public-core eligible: " + str(row.get("id")))
by_id = {row["id"]: row for row in DATA["artifacts"]}
if by_id.get("gpen-implementation", {}).get("public_core_eligible") is not False:
    errors.append("GPEN implementation must remain excluded from the public core")
if errors:
    raise SystemExit("artifact rights validation failed:\n" + "\n".join(errors))
print("artifact rights validation passed:", len(DATA["artifacts"]), "artifacts")

#!/usr/bin/env bash
# Validates every golden Bundle with the official HL7 FHIR validator.
# Fails (exit 1) on any error or fatal issue; prints every warning so they can be reviewed and listed in the README.
# Needs Java 17+ and network access to packages.fhir.org and tx.fhir.org (terminology checks stay ON).
set -euo pipefail

VERSION="7.0.8"
SHA256="c7c901a978bf9edc8511ffc957cdfa64bda72c500c6461cfe97a254d97759407"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
CACHE="${V2FHIR_CACHE:-$HOME/.cache/v2fhir}"
JAR="${V2FHIR_VALIDATOR_JAR:-$CACHE/validator_cli.jar}"
OUT="${1:-$ROOT/out/validation}"

mkdir -p "$CACHE" "$OUT"
if [[ ! -f "$JAR" ]]; then
  echo "Downloading validator_cli.jar $VERSION"
  curl -fsSL -o "$JAR" "https://github.com/hapifhir/org.hl7.fhir.core/releases/download/$VERSION/validator_cli.jar"
fi
echo "$SHA256  $JAR" | sha256sum -c --quiet - || { echo "validator jar checksum mismatch" >&2; exit 2; }

mapfile -t FILES < <(find "$ROOT/tests" -path '*/expected/*' \( -name '*.message.json' -o -name '*.transaction.json' \) | sort)
echo "Validating ${#FILES[@]} bundles"

# -ig v2mappings: the IG's CodeSystems (provenance activity). -ig config/fhir: the example site's published extensions.
java -jar "$JAR" "${FILES[@]}" -version 4.0.1 \
  -ig hl7.fhir.uv.v2mappings#1.0.0 -ig "$ROOT/config/fhir" \
  -output "$OUT/validation.json" > "$OUT/validator.log" 2>&1 || true

python3 -I - "$OUT/validation.json" "$ROOT" <<'PY'
import collections, json, sys
data = json.load(open(sys.argv[1]))
root = sys.argv[2]
outcomes = [e["resource"] for e in data["entry"]] if data["resourceType"] == "Bundle" else [data]
errors, warnings = [], collections.Counter()
for oo in outcomes:
    src = next((x.get("valueString") for x in oo.get("extension", []) if x["url"].endswith("file")), "?").replace(root + "/", "")
    for i in oo.get("issue", []):
        text = i.get("details", {}).get("text", "")
        where = (i.get("expression") or i.get("location") or [""])[0]
        if i["severity"] in ("error", "fatal"):
            errors.append(f"{src}: {where}: {text}")
        elif i["severity"] == "warning":
            # Group identical warnings: strip entry indexes so the list is readable.
            key = text.split(" (this element is")[0]
            warnings[key[:220]] += 1
print(f"files: {len(outcomes)}  errors: {len(errors)}  warnings: {sum(warnings.values())}")
for k, n in warnings.most_common():
    print(f"  WARN x{n}: {k}")
for e in errors:
    print(f"  ERROR: {e}")
sys.exit(1 if errors else 0)
PY

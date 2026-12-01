# CLAUDE.md: HL7 v2 → FHIR R4 translator

Deterministic C#/.NET translator from HL7 v2 messages to FHIR R4 Bundles, following the
**HL7 Version 2 to FHIR IG 1.0.0** (http://hl7.org/fhir/uv/v2mappings/STU1/). An optional Claude-API
agent sits on top for triage and mapping proposals.

## Commands
```bash
dotnet build                      # warnings are errors
dotnet test                       # all tests; no API key needed
UPDATE_GOLDEN=1 dotnet test --project tests/V2Fhir.Golden.Tests   # rewrite expected golden files, then review the diff
dotnet run --project src/V2Fhir.Cli -- translate <file.hl7> -o out/ --config config/example.site-profile.json
dotnet run --project src/V2Fhir.Cli -- translate <file.hl7> -o out/ --output transaction
scripts/validate.sh               # official HL7 validator over all golden outputs (needs Java 17+, network)
dotnet run --project src/V2Fhir.Agent -- triage out/<name>.report.json --message <file.hl7>   # needs ANTHROPIC_API_KEY
dotnet run --project src/V2Fhir.Agent -- allowlist   # after adding a reviewed synthetic fixture
python3 -I tests/V2Fhir.Golden.Tests/tools/mkfixtures.py tests/V2Fhir.Golden.Tests/testdata/adt_a01   # regenerate fixtures
```

## Layout
- `src/V2Fhir.Core`: parsing, data types, terminology, mapping, pipeline, report. **No LLM code, no network.**
- `src/V2Fhir.Cli`: `v2fhir` command line.
- `src/V2Fhir.Agent`: `v2fhir-agent`. It is the only project that talks to the Claude API. Core never references it.
- `tests/*`: unit tests (Core), golden tests (Golden), egress and agent tests (Agent).
- `ig/hl7.fhir.uv.v2mappings-1.0.0/`: ConceptMaps vendored from the published IG package (CC0). Read-only.
- `docs/mapping-decisions.md`: every deviation from the IG, and every implementer decision the IG leaves open.

## Non-negotiable rules
1. **Determinism.** The same input and config must give the same output. The only exceptions are injected values (`IClock`, `IIdGenerator` for Bundle.id).
   Resource IDs are UUIDv5 values from natural keys. No `DateTime.Now`, `Guid.NewGuid()` or unordered dictionary iteration in mapping code.
2. **No LLM at runtime in the translation path.** The agent only proposes; a human reviews and commits.
3. **Never invent data.** If a required FHIR element has no source value, follow the IG (nullFlavor `UNK` etc.) or report an error.
4. **Never silently drop data.** Every populated v2 leaf position must be claimed by a mapper (`ctx.Claim`/`ctx.Ignore`).
   Otherwise the completeness pass reports it as `Unmapped`. Never call `Claim` for something you did not map.
5. **Cite the IG.** Every mapper and converter carries `[IgMap("<ConceptMap id>")]`. Deviations go in `docs/mapping-decisions.md`.
6. **Site-specific behavior lives in config** (`SiteProfile`): identifier systems, code tables, Z-segments, time zone. Never hard-code a site.
7. **Bad message → structured `TranslationError`.** The batch continues.
8. **v2 `""` (explicit null) ≠ empty (absent).** Both are handled explicitly; see `V2Value`.

## Data safety
- Use only synthetic test messages (written here, or public IG samples). Never ask for or commit real patient data.
- **Never log field values or identifiers.** Logs may contain message index, hash prefix, positions, codes and counts. `--log-sensitive` is off by default.
- Translation reports contain positions, types and lengths, **never values**.
- The agent sends data only through `OutboundGate`:
  - structural metadata, repo text, and synthetic fixtures whose SHA-256 is in `testdata/synthetic-allowlist.json`
  - enforced by tests in `tests/V2Fhir.Agent.Tests`
- No secrets in the repo. `ANTHROPIC_API_KEY` comes from the environment only.
- New fixtures must be synthetic; add them to the allowlist (`v2fhir-agent allowlist`) only after review.
  `Every_golden_fixture_is_on_the_synthetic_allowlist` fails until you do.

## Conventions
- .NET 10 LTS, C# latest, nullable on, warnings as errors, central package versions in `Directory.Packages.props`.
- Firely SDK 6.x: use `new JsonSerializerOptions().ForFhir(...)` (System.Text.Json). Do not use the obsolete `FhirJsonParser`.
- xunit.v3 on Microsoft Testing Platform (`global.json` → `test.runner`).
- Golden files: `tests/V2Fhir.Golden.Tests/testdata/<type>/<case>.hl7`, with outputs in `expected/<case>.{message,transaction,report}.json`.
  Never edit expected files by hand to make a test pass. Regenerate them and review the diff.
- **Never loosen a test or validation to get a pass.** The validator must report 0 errors; warnings are listed in the README.
- Small commits; one concern per commit.
- Validator: `scripts/validate.sh` must report 0 errors. A deviation from an IG row needed to get there is documented as an MD
  entry, never by loosening validation (no `-tx n/a`, no `-allow-any-extensions`).
- New IG rows: `IgCoverageTests` fails until each field of an implemented IG map is exercised by a golden or listed
  under "Deferred IG rows" in `docs/mapping-decisions.md`.
- **Adding a message type:** add an `IMessageMapper` and register it in `MessageMapperRegistry.Default`. Add goldens. No pipeline changes.

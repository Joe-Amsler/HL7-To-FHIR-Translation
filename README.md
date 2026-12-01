# v2fhir: HL7 v2 → FHIR R4 translator

A deterministic C#/.NET translator from HL7 v2 messages to FHIR R4 Bundles, following the
**HL7 Version 2 to FHIR Implementation Guide 1.0.0** (http://hl7.org/fhir/uv/v2mappings/STU1/). An optional Claude-based
review agent sits on top: it triages failures, explains unmapped fields and proposes mapping changes with tests.
A human reviews and commits every proposal.

- **Deterministic.** The same input and site profile give byte-identical output. The only injected values are Bundle.id and the transformation timestamp.
- **Nothing is dropped silently.** Each message gets a translation report that lists *every* populated v2 position as `mapped`, `ignored` (with reason), `explicitNull` or `unmapped`.
- **No LLM in the translation path, and no network.** The core builds, runs and passes all tests with no API key.

**Status: Milestone 1 (ADT^A01).** M2 (A04/A08) and M3 (ORU^R01) are next.

## Quick start

Requires the .NET 10 SDK. Validation additionally needs Java 17+ and network access.

```bash
dotnet build
```

```bash
dotnet test
```

```bash
dotnet run --project src/V2Fhir.Cli -- translate tests/V2Fhir.Golden.Tests/testdata/adt_a01/full.hl7 -o out/
```

```bash
dotnet run --project src/V2Fhir.Cli -- translate tests/V2Fhir.Golden.Tests/testdata/adt_a01/full.hl7 -o out/ --output transaction
```

```bash
scripts/validate.sh
```

### `v2fhir translate <file-or-dir> -o <dir>`

| Option | Meaning |
|---|---|
| `--config, -c` | Site profile JSON (default `config/example.site-profile.json`) |
| `--output message\|transaction` | Bundle type (default `message`, as the IG says) |
| `--no-validate` | Skip the in-process Firely check |
| `--verbose` | Debug logs (still never logs message content) |

- **Input:** one or more messages per file. CR, LF or CRLF line endings, MLLP framing and FHS/BHS batch envelopes are all accepted.
- **Output:** each message produces `<name>.message.json` (or `.transaction.json`) plus `<name>.report.json`.
- **Errors:** a bad message produces a report with a structured error, and the batch continues.
- **Exit code:** `1` if any message failed or completed with errors.

## How it works

```
ingest → parse → detect → map → validate → emit (Bundle + translation report)
```

| Stage | Where | What |
|---|---|---|
| Ingest | `Core/Ingest/MessageSplitter` | MLLP, batches, charset from MSH-18 |
| Parse | `Core/Parsing/V2Parser` | Our own version-agnostic tokenizer. Custom delimiters; all escape sequences; `""` (explicit null) kept distinct from empty; positions tracked to subcomponent level |
| Detect | `TranslationPipeline` | MSH-9 code + event → an `IMessageMapper` from `MessageMapperRegistry` |
| Map | `Core/Mapping/Segments/*`, `Core/Mapping/DataTypes/*` | One class per IG segment/data-type map, each citing its IG ConceptMap (`[IgMap("segment-pid-to-patient")]`). Every consumed position is *claimed*. |
| Validate | `InProcessValidator` | Firely SDK model validation (fast, offline). The official HL7 validator is the acceptance gate (`scripts/validate.sh`). |
| Report | `CompletenessPass` | Every populated position not claimed is reported `unmapped`, with the IG maps that cover it |

**Adding a message type** needs no pipeline change: implement `IMessageMapper`, register it in `MessageMapperRegistry.Default`, and add golden fixtures.

### FHIR modelling in brief (details in `docs/mapping-decisions.md`)

- **Bundle types.** A `message` Bundle is a notification: entry 0 is the `MessageHeader` (what happened, from whom), and the receiver decides what to store. A `transaction` Bundle instructs a server, and each entry carries a request:
  - `PUT Patient?identifier=sys|val` (conditional update) for Patient, Encounter and Account
  - `POST` with `ifNoneExist` (conditional create) for Practitioner and Organization
  - plain `POST` for event records
- **References.** Entries reference each other by `urn:uuid:` fullUrls. The UUIDs are UUIDv5 values derived from natural keys (MRN, visit number, …). An A01 and a later A08 for the same MRN therefore produce the same Patient fullUrl.
- **Identifier systems.** FHIR needs URI identifier systems. v2 assigning authorities (`HOSP`) are mapped to URIs in the site profile; OIDs become `urn:oid:`. Unresolved authorities become `Identifier.assigner` and raise a warning.
- **Dates.** A FHIR `dateTime` with a time needs an offset. We use the DTM's own offset, else the site's IANA time zone (DST-aware); otherwise only the date is kept, with a warning. Precision is preserved, and seconds are zero-filled where FHIR requires them, as the spec allows.
- **Provenance.** Separate Provenance resources record who sent the message (MSH), the event (EVN) and our transformation (with a Device for the translator).

## Site profile (`config/example.site-profile.json`)

All site-specific behaviour lives here: the ID namespace, time zone, message-control-ID system, identifier-system rules, local coding systems, ConceptMap additions (an IG mapping can only be replaced with `override: true` plus a reason), Z-segment rules (`ignore` with a reason, or map to an extension), ignored fields, the PID-19 national id rule, and a default telecom system.

The example uses the reserved `.test` domain. A site's own extensions must be published as StructureDefinitions (see `config/fhir/`) so validators can check them.

## Testing

| Suite | What |
|---|---|
| `tests/V2Fhir.Core.Tests` (149) | Tokenizer, escapes, ingest, DTM/time zones/DST, every data-type converter, ConceptMaps, THO code checks, UUIDv5 (RFC 9562 vector), report completeness. Includes a **differential test** against an independent parser (Efferent HL7-V2, test-only). |
| `tests/V2Fhir.Golden.Tests` (61) | 23 synthetic ADT fixtures → expected message + transaction Bundles and reports. Also determinism, repeat-message idempotency, batch isolation, **no values in logs or reports**, and **IG coverage** (every row of each implemented IG map is exercised or listed as deferred). |
| `tests/V2Fhir.Agent.Tests` (14) | The agent loop over a fake transport: no values leave the process, tampered reports and fixtures are refused, and repository reads are allowlisted. |

**Updating goldens.** To accept a deliberate change, run `UPDATE_GOLDEN=1 dotnet test --project tests/V2Fhir.Golden.Tests` and review the diff. Fixtures are generated by `tests/V2Fhir.Golden.Tests/tools/mkfixtures.py`. All of them are synthetic.

### Official validator results (validator_cli 7.0.8, `-version 4.0.1`, terminology server on)

**46 Bundles, 0 errors.** The warnings, all reviewed:

| Count | Warning | Why it is there |
|---|---|---|
| 436 | dom-6: resource should have narrative | Best-practice. The IG does not generate narrative. |
| 134 | Provenance.activity not in R4 provenance-activity-type value set | The IG prescribes its own `v2-fhir-transformation` code and "message - …" / "event - …" activity text (extensible binding). |
| 88 | Coding has neither system nor code | Those same IG-prescribed display-only Provenance activity codings. |
| 68 | Identifier.type not in IdentifierType value set | v2-0203 codes such as SS, AN, VN, PI are valid but outside the small R4 value set (extensible binding). |
| 16 | Coding has no system | Codes from user-defined v2 tables with no HL7 Terminology code system (e.g. 0023, 0296), or a code not in its THO table. We do not invent a system (MD-025). Configure `codingSystems` per site. |
| 6 | NullFlavor#UNK not in ActEncounterCode | Encounter.class when PV1-2 is empty or unknown (MD-021). |
| 2 | Not in PurposeOfUse value set | EVN-4 event reason code (v2-0062) in Provenance.reason (extensible binding). |
| 2 | ValueSet `country` not found | Validator-side: the citizenship/nationality extension binds to an R5 value set. |
| 2 | v2-0002 code not in MaritalStatus value set | The original v2 coding kept next to the translated one, by design (MD-011). |
| 2 | Example site code system not found | The example profile's local `99EXSVC` system. |

## Review agent (optional): `v2fhir-agent`

```bash
dotnet run --project src/V2Fhir.Agent -- triage out/full.report.json --message <file.hl7>
```

```bash
dotnet run --project src/V2Fhir.Agent -- explain out/full.report.json --focus PID-10
```

```bash
dotnet run --project src/V2Fhir.Agent -- propose out/full.report.json --focus PV1-37
```

- **Model and API.** Uses the Claude Messages API (Claude Sonnet 5.5, `claude-sonnet-5-5`, by default; `--model` to change), with server-side refusal fallback enabled.
- **Key.** Needs `ANTHROPIC_API_KEY` from the environment. Without it the agent exits with a message, and nothing else is affected.
- **Triage and explain: one request, no tools.** The context is assembled locally and deterministically: the report's problems (mapped positions only counted), the IG ConceptMap rows for exactly those fields, and an index of `docs/mapping-decisions.md`. Triage of `full.hl7` is about 8K characters, roughly 2-3K input tokens. A test fails if it grows past 20K characters.
- **Propose: a short tool loop.** It can read source, IG maps and fixtures, has a turn budget (`--max-turns`, default 6) that the model is told about, and uses prompt caching. A `submit_proposal` tool writes `summary.md`, `change.diff` and `tests.diff` under `proposals/` (git-ignored). **Nothing is applied or committed.** Review, then `git apply`.
- **Progress.** Each call prints its turn, stop reason, tools used and token counts to stderr.
- **Why the Messages API?** Every byte sent must pass through our gate, and no session history may be stored remotely. That rules out a hosted agent runtime here.

### What the agent can send (enforced in code, tested)
- **Structural metadata only.** Positions, statuses, v2 data types, lengths, *shapes* (`A9`, `9x9x9`), issue codes, and IG field names and map ids. Every field is validated against a closed format; free-text fields are dropped.
- **Repository text.** Only under `src/`, `docs/`, `ig/`, `config/fhir/`, plus README, CLAUDE.md and the example profile. Never test data, never anything outside the repo.
- **Synthetic fixtures** whose SHA-256 is in `tests/V2Fhir.Golden.Tests/testdata/synthetic-allowlist.json`. Regenerate it with `v2fhir-agent allowlist`, only after reviewing new fixtures.
- **Backstop.** An HTTP handler refuses to send any request containing a value from the message under analysis.

## Data safety

- Only synthetic or public test messages are used; there is no real patient data in this repo.
- Logs contain message index, a 16-hex hash prefix, issue codes and counts, never field values or identifiers. A test enforces this across all fixtures.
- Translation reports contain no values (same test).
- No secrets are in the repository.

## What M1 maps

ADT^A01: MSH, EVN, PID, PV1. The output Bundle contains:

| Resources | Source |
|---|---|
| MessageHeader | MSH |
| Patient | PID, plus Account from PID-18 |
| Encounter | PV1 |
| Practitioner | PV1 doctors, EVN-5 |
| Location chain (facility → building → point of care → floor → room → bed) | PV1-3/6/11/42 |
| Organization | MSH-4, MSH-22, unresolved assigning authorities |
| Three Provenance resources | message source (MSH), event (EVN), transformation |
| Device | the translator, as the transformation agent |

**Not mapped yet.** These are reported `unmapped`, never dropped:
- the other ADT_A01 segments (PD1, NK1, PV2, AL1, DG1, PR1, GT1, IN1, …)
- the deferred PID/PV1/MSH rows listed in `docs/mapping-decisions.md`
- PV1-20 (Coverage, planned for M2)

## Layout

```
src/V2Fhir.Core     parser, data types, terminology, mappers, pipeline, report (no network, no LLM)
src/V2Fhir.Cli      v2fhir command line
src/V2Fhir.Agent    v2fhir-agent (the only project that talks to the Claude API)
tests/              Core unit tests, golden tests, agent egress tests
ig/                 ConceptMaps vendored from the IG 1.0.0 package (CC0)
config/             example site profile and its published extension
docs/               mapping-decisions.md (all deviations and implementer decisions)
scripts/validate.sh official HL7 validator over all golden Bundles
tools/              generator for the embedded HL7 Terminology v2 code lists
```

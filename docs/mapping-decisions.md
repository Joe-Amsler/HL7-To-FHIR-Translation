# Mapping decisions and deviations

This file records decisions made **against the HL7 Version 2 to FHIR IG 1.0.0**
(http://hl7.org/fhir/uv/v2mappings/STU1/, package `hl7.fhir.uv.v2mappings#1.0.0`). It covers two kinds:
- **Implementer decisions:** where the IG says "the implementer decides", the IG is silent, or several options are allowed.
- **Deviations:** where we do something other than what the IG map says, and why.

Each entry has an ID cited from code (`// see MD-xxx`). The IG coverage test fails if an IG map row is neither
implemented nor listed under *Deferred rows* below.

## General

### MD-001: Source of IG content
**Decision.** We vendor the ConceptMap JSON from the published package rather than converting the CSVs in the GitHub repo.
**Why.** The published JSON is the normative artifact, it is CC0, and it saves a conversion step that could introduce errors.
**IG.** Same content, tag `1.0.0`.

### MD-002: v2 explicit null `""` vs empty
**Decision.** The parser keeps three states per leaf: `Absent` (empty), `ExplicitNull` (`""`) and `Value`. A mapper never turns `""` into a FHIR value:
- The element is omitted, and the position is reported as `ExplicitNull` in the translation report.
- In `message` output the receiver can see that the sender asked for a delete.
- In `transaction` output the conditional `PUT` replaces the whole resource, so the element really is removed on the server.

**IG.** The IG says nothing about `""`. In the v2 base standard (chapter 2, null values in fields), `""` is an explicit null:
any existing value in the receiving system should be deleted. This is a paraphrase, not a quote.

### MD-003: Parser is version-agnostic
**Decision.** We use our own ER7 tokenizer (no nHapi). Fields are addressed by number, so v2.3 to v2.8 messages parse alike.
Z-segments and unknown segments are kept in the tree, so the report always sees them.

### MD-004: Whitespace-only values
**Decision.** A leaf containing only spaces is treated as `Absent`. An `Information` issue `parse.whitespace-only-value` records it.
**Why.** FHIR strings must not be blank, and whitespace carries no clinical information. The issue keeps this from being silent.

### MD-005: Time zones for DTM → dateTime/instant
**FHIR rule.** A `dateTime` that has a time SHALL have a zone offset, and `instant` always needs one.

**Decision.** The offset is resolved in this order:
1. The DTM's own offset.
2. The configured site IANA zone (`defaultTimeZone`, DST-aware).
3. Otherwise, for `dateTime` we keep only the date and raise warning `datatype.missing-timezone`. For `instant` the element is not populated and an error is raised.

Special cases in the site zone:
- **Ambiguous local time** (fall-back overlap): we use the earlier, daylight offset and raise warning `datatype.ambiguous-local-time`.
- **Non-existent local time** (spring-forward gap): this is an error, and only the date is kept.

**Why.** The alternative was guessing an offset, which would invent data. Truncating to the date keeps only what is certain.

**IG.** The DTM → dateTime map says to use ISO 8601 and leaves offsets to the implementer.

### MD-006: Zero-filling seconds
**Decision.** When the DTM has hour or minute precision, seconds are written as `:00`, and an Information issue `datatype.seconds-zero-filled` records it.
**Why.** FHIR R4 (https://hl7.org/fhir/R4/datatypes.html#dateTime) says of `dateTime` and `instant`: "Seconds must be provided due to schema type constraints but may be zero-filled and may be ignored at receiver discretion."
This replaces the `strictInstantPrecision` option floated in the plan, because the spec already allows zero-filling.

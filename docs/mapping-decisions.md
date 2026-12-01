# Mapping decisions and deviations

This file records two kinds of decision made against the **HL7 Version 2 to FHIR IG 1.0.0**
(http://hl7.org/fhir/uv/v2mappings/STU1/, package `hl7.fhir.uv.v2mappings#1.0.0`):
- **Implementer decisions:** where the IG says "implementer decides", is silent, or allows several options.
- **Deviations:** where we do something other than what an IG row says, and why.

Code cites these by ID (`// MD-0xx`). The *Deferred IG rows* section at the end is read by `IgCoverageTests`: every
field of an implemented IG segment map must be exercised by a golden fixture or listed there.

Most deviations below were forced by the **official HL7 validator**. An IG row that produces invalid R4 output is
changed, never the validation.

---

## General

### MD-001: Source of IG content
**Decision.** We vendor the ConceptMap JSON from the published package (CC0) into `ig/`, rather than converting the CSVs in the GitHub repo.
**Why.** The published JSON is the normative artifact, and skipping a converter removes a source of errors.

### MD-002: v2 explicit null `""` vs empty
**Decision.** The parser keeps three states per leaf: `Absent` (empty), `ExplicitNull` (`""`) and `Value`.
A `""` never becomes a FHIR value. The target element is omitted and the position is reported as `explicitNull`.
- In `message` output the report tells the receiver that a delete was intended.
- In `transaction` output, the conditional `PUT` replaces the whole resource, so the element is removed on the server.

**IG.** Silent. In the v2 base standard (chapter 2, null values), `""` means "delete any existing value". This is a paraphrase.

### MD-003: Version-agnostic parser
**Decision.** We use our own ER7 tokenizer (no nHapi). Fields are addressed by number, so v2.3 to v2.8 messages parse alike.
Z-segments and unknown segments are kept in the tree, so the report always sees them.

### MD-004: Whitespace-only values
**Decision.** A whitespace-only value is treated as `Absent`, and issue `parse.whitespace-only-value` records it.
**Why.** FHIR strings must not be blank. The issue keeps the decision from being silent.

### MD-005: Time zones for DTM → dateTime / instant
**FHIR rule.** A `dateTime` that has a time SHALL carry a zone offset, and `instant` always needs one.

**Decision.** The offset is resolved in this order:
1. The DTM's own offset.
2. The configured site IANA zone (`defaultTimeZone`, DST-aware).
3. Otherwise, a `dateTime` keeps only its date (warning `datatype.missing-timezone`), and an `instant` is not populated (error).

Special cases in the site zone:
- **Ambiguous** fall-back times use the earlier, daylight offset (warning).
- **Non-existent** spring-forward times are an error, and only the date is kept.

**Why.** We never guess an offset. Truncating to the date keeps only what is certain.

### MD-006: Zero-filling seconds
**Decision.** A DTM with hour or minute precision gets `:00` seconds, and issue `datatype.seconds-zero-filled` records it.
**Why.** FHIR R4 (https://hl7.org/fhir/R4/datatypes.html#dateTime) says: "Seconds must be provided due to schema type constraints but may be zero-filled and may be ignored at receiver discretion."

### MD-010: Resource identity and transaction requests
**FHIR background.** A `message` Bundle only notifies; what to store is up to the receiver. Create-or-update semantics need a `transaction` Bundle, where each entry carries a `request`.
- "Conditional update" `PUT Patient?identifier=sys|val` updates the patient with that identifier, or creates one.
- "Conditional create" (`POST` + `ifNoneExist`) creates only if no match exists.

**Decision.**
- **Ids.** Every entry has `fullUrl = urn:uuid:<UUIDv5(site namespace, type + natural key)>`. Re-sending a message, or an A08 for the same MRN, therefore yields the same fullUrls. `Resource.id` is left empty, so the server assigns ids.

| Resource | Natural key | Transaction request |
|---|---|---|
| Patient | first identifier whose type is in `patientIdentityTypes` (default `MR`) and that has a system | `PUT Patient?identifier=` (snapshot semantics) |
| Encounter | PV1-19 visit number with a system | `PUT Encounter?identifier=` |
| Account | PID-18 with a system | `PUT Account?identifier=` |
| Practitioner | XCN.1 + resolved XCN.9 system | `POST` + `ifNoneExist`; never updated from ADT, because PV1 XCN data is partial and would erase richer server data |
| Organization | HD/XON with a configured system | `POST` + `ifNoneExist` |
| Location | PL chain (facility → … → bed) | plain `POST` (see below) |
| MessageHeader, Provenance, Device | message control id + role | plain `POST` (event records) |

- **Location.** PL components carry no identifier system, so a conditional create on a bare bed id would match the wrong bed. Locations are created with a plain `POST`, and info issue `map.no-stable-identity` says so.
- **Fallback.** Any resource without a stable identifier falls back to a plain `POST` with a warning, rather than a conditional request on a weak key.
- **Open question for M2:** whether A08 should send `PATCH` instead of `PUT`, so that fields a sender omits are not wiped.

### MD-011: Vocabulary maps keep the original code
**Decision.** When an IG vocabulary ConceptMap translates CWE.1, the translated coding comes first. The original v2 coding is kept as a second coding.
**Why.** FHIR allows several codings for the same concept, and this means no information is lost.

### MD-025: Never assert codes or systems that do not exist
**Decision.** "HL7nnnn" names and default tables resolve to `http://terminology.hl7.org/CodeSystem/v2-nnnn` only when HL7 Terminology (THO 6.5.0, the IG's dependency) has that code system.
- User-defined tables such as 0023, 0296 or 0099 have none. Their codings get no system unless the site maps `HL7nnnn` in `codingSystems`.
- A code missing from a *complete* THO table (e.g. `Q` in table 0002) is written without a system, with a warning. The coding-system component is reported Unmapped.

**Why.** The validator rejects `v2-0296`, which does not exist, and unknown codes in complete code systems. Asserting them would be inventing data.
**Data.** `src/V2Fhir.Core/Terminology/Data/tho-v2-codes.json`, from `tools/extract-tho-v2-codes.py`.

### MD-028: Sender display text goes to `originalText`, not `Coding.display`
**Deviation.** The IG maps CWE.2/CWE.5/CWE.11 to `Coding.display`. In FHIR, `display` must be the code system's own display for that code, and the validator rejects anything else as "Wrong Display Name" (e.g. sender "Roman Catholic" vs THO "Christian: Roman Catholic").

**Decision.**
- **Known system:** the sender's text goes in the R4 core `originalText` extension on that Coding. Its definition: "a human language representation of the concept as seen/selected/uttered by the user".
- **Unknown system:** the coding has no system, so the text stays in `display`; with no system there is nothing to contradict.
- **Unchanged:** CWE.9 (original text) still maps to `CodeableConcept.text`, per the IG.

---

## Data types

### MD-007: CX.4 / XCN.9 / XON.6 assigning authority → Identifier.system
**IG.** "If not in the identifier registry then determine whether organization or system."

**Decision.** The resolution order is:
1. A site `identifierSystems` rule matching HD.1 and/or HD.2.
2. HD.2 with HD.3 = ISO → `urn:oid:`, or UUID → `urn:uuid:`.
3. HD.1, if it is an absolute URI.
4. Otherwise, `Identifier.assigner` → an Organization per HD[Organization], with warning `map.unresolved-identifier-system`.

### MD-008: HD → Organization URI identifiers
**Deviation.** The IG sets `identifier[2].system = urn:ietf:rfc:3986` for HD.3 ISO/UUID but keeps the bare OID as the value. That system requires a URI value, so we write `urn:oid:<HD.2>` / `urn:uuid:<HD.2>`.

### MD-009: Site systems for namespace-only HD
**Decision.** If a site `identifierSystems` rule has only `namespaceId`, its system is also put on Organization.identifier[1], built from HD.1.
**Why.** It gives Organizations a conditional-create key.

### MD-012: CX.3 check digit scheme
**Deviation (left Unmapped).** The IG target extension `namingsystem-checkDigit` has context `NamingSystem` only, so it is invalid on an Identifier.

### MD-013: Multiple given names
**Decision.** XPN.3 ("MARY ANNE") stays one `given` entry; we never split on spaces. The IG leaves this open.

### MD-014: XTN.7 without XTN.6
**Decision.** The IG's value-assembly rows all include XTN.6 (area code). Without it, `value = XTN.7 [+ " X" + XTN.8]`.

### MD-024: contactpoint-* extensions on ContactPoint.value
**Deviation.** The IG places contactpoint-country/area/local/extension on `ContactPoint`. The current definitions (hl7.fhir.uv.extensions.r4, a dependency of the IG package) restrict them to `ContactPoint.value`, and the validator rejects them elsewhere.

### MD-027: Telecoms without a system
**Deviation.**
- **The IG's fix fails validation.** For XTN with neither XTN.3 nor XTN.4, the IG puts a data-absent-reason extension on `ContactPoint.system`. R4 validation rejects it: the binding is required, and constraint cpt-2 needs a system when there is a value.
- **What we do instead.** We use the site's `defaultTelecomSystem` if one is configured. Otherwise the ContactPoint is not emitted, its fields are reported Unmapped, and a warning is raised.
- **Supplement.** Table 0202 `CP` (cellular or mobile phone) additionally maps to `system = phone`. The IG map gives only `use = mobile`. CP is a phone by definition.

---

## Segments

### MD-015: PL → Location
- **Point of care.** PL.1 point of care gets no `physicalType`. The IG assignment `/extension??-poc/` is not a code.
- **PL.10.** PL.10 (comprehensive location id) goes on the most specific Location only. The IG lists it on all six levels, which would give every level the same identifier.
- **Identity.** Each PL component's HD.1 becomes `Location.identifier.value`. Identity is the chain from facility to bed, so bed A in room 401 ≠ bed A in room 402.

### MD-016: MSH-5 receiving application
**Decision.** MSH-5 maps to `destination.name` and `destination.endpoint`. The IG's extra `destination.target(Device)` is omitted.
**Why.** It would duplicate the same HD content.

### MD-017: No copy of the original message
**Deviation.** The IG's Provenance `entity.what(DocumentReference)` carries the base64 original message. It is omitted.
**Why.** It would copy every patient datum a second time, against data minimisation. It can be added later as an opt-in setting.

### MD-018: Provenance targets
**Deviation.** The IG targets Provenance at `Bundle.id`. A Bundle cannot reference itself, and it is never stored in transaction mode. Instead:
- Message-source and event Provenances target the MessageHeader.
- The transformation Provenance targets every produced resource except Provenance and Device.

`recorded` comes from the injected clock.

### MD-019: Endpoint URNs
**Deviation.** For HD.3 = URI the IG builds `"urn:uri:" + HD.2`, but `urn:uri` is not a URN namespace. We use HD.2 itself when it is an absolute URI.

### MD-020: PV1-16 VIP indicator
**Decision.** PV1-16 maps to `Encounter.hospitalization.specialCourtesy` only. The IG also offers `Patient.extension(patient-importance)` "if person-level VIP", but v2 does not say which level applies.

### MD-021: Encounter.class when PV1-2 is empty or unknown
**FHIR rule.** R4 `Encounter.class` is a required Coding (1..1).

**Decision.** If PV1-2 is empty or `""`, or is a code neither the IG map nor a site override translates, the class is `v3-NullFlavor#UNK` with warning `map.nullflavor-used`. This follows the IG's preference for a nullFlavor. Unknown codes are left Unmapped, never forced into v2-0004 or ActCode.

`Encounter.status` follows the IG (PV1-2 map, or `finished` if PV1-45 is valued). Otherwise it is `unknown`, the FHIR code for exactly that case.

### MD-022: PV1-11 temporary location
**Deviation.** The IG adds `subject-locationClassification = temporary`. That extension is R5-only (hl7.fhir.uv.extensions 5.x) and not in R4 core, so the `active` location is emitted without it.

### MD-023: MessageHeader.eventCoding display
**Deviation.** IG MSG[Coding] sets `display = MSG.1^MSG.2^MSG.3` (e.g. `ADT^A01^ADT_A01`). That is not the v2-0003 display for `A01`, and the validator rejects it.
- The coding carries system and code only.
- MSH-9.1 and MSH-9.3 are reported Ignored ("implied by the trigger event").
- They still appear in Provenance `activity` text, as the IG prescribes there.

### MD-026: Missing segments
**Decision.**
- **PID or PV1 missing** in an ADT_A01: error `structure.missing-required-segment`, and the message fails. No partial Bundle is emitted.
- **EVN missing:** accepted with a warning. Only the event Provenance depends on it.

### Other implementer decisions recorded in code
- **Ignored with a reason:**
  - MSH-1, MSH-2 (delimiters), MSH-12 (version), MSH-15, MSH-16 (acknowledgment types), MSH-18 (consumed while decoding)
  - EVN-1 (duplicates MSH-9.2)
  - PID-1, PV1-1 (set IDs)
  - PID-24 when PID-25 is valued, and PID-30 when PID-29 is valued (IG conditions)
  - XTN.1 when XTN.7/XTN.12 are valued (IG condition)
- **PID-6 mother's maiden name:** only the family name (FN.1) goes into the extension string. Other XPN parts are reported Unmapped.
- **PID-12 county:** mapped only when the IG condition picks a single address. With several addresses it is reported Unmapped.
- **PID-19:** realm-specific, so `pid19` in the site profile defaults to the IG's US mapping (`http://hl7.org/fhir/sid/us-ssn`, type SS).
- **DLN.2 issuing state:** becomes `Identifier.system` only through a site rule. A bare state code is not a URI.
- **Inverted periods** (FHIR per-1): the start is kept. The end is reported Unmapped with error `map.inverted-period`.
- **PV1-40 bed status:** handled as IS or CWE. CWE.3 is consumed only when it names table 0116.

---

## Deferred IG rows

These rows of the IG maps implemented in M1 are **not yet mapped**. Populated values are reported as Unmapped, never dropped.

- `PID-21` Mother's identifier → RelatedPerson (IG CX[RelatedPerson-Mother]); planned together with NK1.
- `PID-35` Species code → patient-animal extension (veterinary).
- `PID-36` Breed code → patient-animal extension (veterinary).
- `PID-39` Tribal citizenship; realm-specific vocabulary.
- `PV1-37` Discharged to location (DLD) → hospitalization.destination Location.
- `PV1-53` Pending episode of care.
- `PV1-54` Episode of care identifier.
- `MSH-8` Security → meta.security (the IG maps a string to a Coding; needs a decision).
- `MSH-19` Principal language of message (IG "unspecified mapping").
- `MSH-23` Receiving responsible organization.
- `MSH-24` Sending network address.
- `MSH-25` Receiving network address.
- `MSH-26` Security classification tag.
- `MSH-27` Security handling instructions.

Segments of the ADT_A01 structure not mapped in M1 are reported as Unmapped, with the IG maps that cover them:
PD1, NK1, PV2, ROL, PRT, DB1, OBX, AL1, IAM, DG1, DRG, PR1, GT1, IN1/IN2/IN3, ACC, UB1, UB2, PDA, ARV, SFT, UAC.

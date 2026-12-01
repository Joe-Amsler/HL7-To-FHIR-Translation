using Hl7.Fhir.Model;
using Hl7.Fhir.Validation;
using V2Fhir.Core.Diagnostics;

namespace V2Fhir.Core.Pipeline;

/// <summary>
/// Fast offline check with the Firely SDK's model attributes (cardinality, primitive formats).
/// It is a first line of defence only; the official HL7 validator (scripts/validate.sh) is the acceptance gate.
/// </summary>
public static class InProcessValidator
{
    public static IReadOnlyList<Issue> Validate(Bundle bundle)
    {
        var issues = new List<Issue>();
        foreach (var result in bundle.Validate(ModelInfo.ModelInspector, NarrativeValidationKind.FhirXhtml, null, true))
        {
            // Only the error code and element name are kept: library messages may quote instance values.
            issues.Add(Issue.Error(IssueCodes.FhirValidation, "validate", null, $"Firely {result.ErrorCode} at {result.MemberName}"));
        }

        return issues;
    }
}

using System.Text.Json;
using Hl7.Fhir.Model;
using Hl7.Fhir.Serialization;

namespace V2Fhir.Core.Pipeline;

/// <summary>FHIR JSON (de)serialization with the Firely 6 System.Text.Json converter. Output is pretty and stable.</summary>
public static class FhirJson
{
    private static readonly JsonSerializerOptions Options = new JsonSerializerOptions().ForFhir().Pretty();

    public static string Serialize(Resource resource) => JsonSerializer.Serialize(resource, Options).ReplaceLineEndings("\n") + "\n";

    public static T Deserialize<T>(string json)
        where T : Resource => JsonSerializer.Deserialize<T>(json, Options) ?? throw new JsonException("empty resource");
}

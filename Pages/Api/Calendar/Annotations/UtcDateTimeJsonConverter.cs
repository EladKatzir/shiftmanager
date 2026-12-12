using System.Text.Json;
using System.Text.Json.Serialization;

namespace ShiftManager.Pages.Api.Calendar.Annotations;

/// <summary>
/// Every <see cref="DateTime"/> of the annotation endpoints is a UTC instant (the columns are written from
/// <c>TimeProvider.GetUtcNow()</c>), but EF Core + SQLite materialises them as <see cref="DateTimeKind.Unspecified"/> and
/// System.Text.Json writes such a value WITHOUT a zone designator — which a browser's <c>new Date(...)</c> reads as LOCAL time
/// (a note written at 12:00 UTC would show as 12:00 in Israel, 2-3 hours early). This converter makes the wire say what the
/// value is: Unspecified is UTC, Local is converted, and the text always ends in <c>Z</c>. It is registered on
/// <see cref="AnnotationEndpointModel.JsonOptions"/>, so Cell, the note results and both histories are right at once.
/// Reading is the framework's own.
/// </summary>
public sealed class UtcDateTimeJsonConverter : JsonConverter<DateTime>
{
    public override DateTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.GetDateTime();

    public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options)
    {
        var utc = value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
        };
        writer.WriteStringValue(utc);
    }
}

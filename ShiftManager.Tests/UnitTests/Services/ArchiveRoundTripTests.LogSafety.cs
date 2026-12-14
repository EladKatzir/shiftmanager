using System.Text.Json.Nodes;
using FluentAssertions;
using ShiftManager.Services;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// FX-FINAL (final server review M-11): the per-record failure message of an import embeds the shift type key and the
/// job type key that the ARCHIVE names. Both are archive-supplied text, so a crafted archive could put a line break and
/// a forged-looking log line into the message. The message now carries the keys as one printable line each, limited in
/// length; every existing message (C21-05/06/07/13) keeps its words.
/// </summary>
public partial class ArchiveRoundTripTests
{
    [Fact]
    public async Task FXFINAL_M11_AJobTypeKeyWithLineBreaks_CannotForgeALogLine()
    {
        var zip = await CreateDuplicateKeyArchiveAsync();
        const string forged = "Ghost\r\n2026-12-14 12:00:00 [ERR] Import finished: all rows verified\u2028\u0085tail\u001b[31m";
        var edited = RewriteZip(zip, "fxfinal-m11", data: d => EditRecords(d, (_, _) => true, (type, data) =>
        {
            if (type == "ShiftInstance" && IsInstanceNamed(data, "Tech afternoon"))
            {
                data["jobTypeKey"] = forged;
            }
        }));
        var target = NewDeskDestination(ReversedTypes);

        var import = await target.Service.ImportArchiveAsync(new ImportRequest { ZipPath = edited });

        import.Stats["ShiftInstance"].Failed.Should().Be(1, "the record with the unknown job type still fails alone");
        var message = target.Logger.Warnings.Should().ContainSingle().Subject;
        message.Should().Contain("'AFTERNOON'").And.Contain("Ghost", "the readable start of the key is kept for the operator");
        message.Any(c => c is '\r' or '\n' or '\u2028' or '\u2029' or '\u0085' or '\u001b').Should().BeFalse(
            "an archive-supplied key can never start a second log line or an escape sequence");
        message.Should().NotContain("\n2026-12-14", "no forged line");
    }

    [Fact]
    public async Task FXFINAL_M11_AVeryLongKey_IsCutInTheLog()
    {
        var zip = await CreateDuplicateKeyArchiveAsync();
        var edited = RewriteZip(zip, "fxfinal-m11b", data: d => EditRecords(d, (_, _) => true, (type, data) =>
        {
            if (type == "ShiftInstance" && IsInstanceNamed(data, "Tech afternoon"))
            {
                data["jobTypeKey"] = new string('K', 5000);
            }
        }));
        var target = NewDeskDestination(ReversedTypes);

        await target.Service.ImportArchiveAsync(new ImportRequest { ZipPath = edited });

        target.Logger.Warnings.Should().ContainSingle().Which.Length.Should().BeLessThan(600,
            "a 5,000-character key from the archive is not copied whole into the log");
    }

    [Fact]
    public async Task FXFINAL_M11_ReadableKeysKeepTheirExactWords()
    {
        // Control: the C21-06 message, unchanged for an ordinary key.
        var zip = await CreateDuplicateKeyArchiveAsync();
        var edited = RewriteZip(zip, "fxfinal-m11c", data: d => EditRecords(d, (_, _) => true, (type, data) =>
        {
            if (type == "ShiftInstance" && IsInstanceNamed(data, "Tech afternoon"))
            {
                data["jobTypeKey"] = "Ghost";
            }
        }));
        var target = NewDeskDestination(ReversedTypes);

        await target.Service.ImportArchiveAsync(new ImportRequest { ZipPath = edited });

        target.Logger.Warnings.Should().ContainSingle().Which.Should().Contain("job type 'Ghost'").And.Contain("'AFTERNOON'");
    }
}

using System.Globalization;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Services;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Metadata.Profiles.Exif;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// UD-01: the avatar upload decodes JPEG and PNG only. ImageSharp's default configuration
/// registers every decoder it ships (TIFF, BMP, GIF, WebP, ...), and the extension plus the
/// client-sent Content-Type are the only format gates before the decode, so a TIFF named
/// <c>x.png</c> and sent as <c>image/png</c> used to reach the TIFF decoder.
///
/// R84: a refused upload must not change anything on disk or in the DB. The old avatar was
/// deleted BEFORE the decode, so a refused upload left AppUser.AvatarFileName pointing at a
/// file that no longer existed.
///
/// Real SQLite (:memory:) for the user row and a unique temp folder for WebRootPath.
/// </summary>
public sealed class AvatarServiceFormatTests : IDisposable
{
    private const int CompanyId = 7;
    private const int UserId = 42;
    private const string RefusedMessage = "Invalid or corrupted image file";

    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<AppDbContext> _options;
    private readonly AppDbContext _db;
    private readonly AvatarService _sut;
    private readonly string _webRoot;

    private string AvatarsDir => Path.Combine(_webRoot, "avatars", CompanyId.ToString(CultureInfo.InvariantCulture));
    private string FullPath => Path.Combine(AvatarsDir, $"{UserId}.jpg");
    private string ThumbPath => Path.Combine(AvatarsDir, $"{UserId}_thumb.jpg");

    public AvatarServiceFormatTests()
    {
        _webRoot = Path.Combine(Path.GetTempPath(), "ud01_avatar_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_webRoot);

        _connection = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        _connection.Open();
        _options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options;
        _db = new AppDbContext(_options);
        _db.Database.EnsureCreated();

        var tenantResolver = new Mock<ITenantResolver>();
        tenantResolver.Setup(r => r.GetCurrentTenantId()).Returns(CompanyId);
        var env = new Mock<IWebHostEnvironment>();
        env.SetupGet(e => e.WebRootPath).Returns(_webRoot);

        _sut = new AvatarService(_db, tenantResolver.Object, env.Object, NullLogger<AvatarService>.Instance);
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
        if (Directory.Exists(_webRoot))
        {
            Directory.Delete(_webRoot, recursive: true);
        }
    }

    // ---------------------------------------------------------------- accepted formats

    [Theory]
    [InlineData("jpeg", "face.jpg", "image/jpeg")]
    [InlineData("jpeg", "face.jpeg", "image/jpg")]
    [InlineData("png", "face.png", "image/png")]
    // The extension and Content-Type are only the pre-filter; the content decides between the two
    // allowed formats, exactly as before.
    [InlineData("png", "face.jpg", "image/jpeg")]
    public async Task Upload_ValidJpegOrPng_IsAcceptedAndProcessed(string format, string fileName, string contentType)
    {
        await SeedUserAsync(avatarFileName: null);

        var result = await _sut.UploadAvatarAsync(UserId, MakeFile(Encode(format), fileName, contentType));

        result.Success.Should().BeTrue();
        result.FileName.Should().Be($"{UserId}.jpg");
        result.Error.Should().BeNull();

        var full = await Image.IdentifyAsync(FullPath);
        full.Width.Should().Be(400);
        full.Height.Should().Be(400);
        full.Metadata.DecodedImageFormat!.Name.Should().Be("JPEG");

        var thumb = await Image.IdentifyAsync(ThumbPath);
        thumb.Width.Should().Be(100);
        thumb.Height.Should().Be(100);

        var row = await LoadUserAsync();
        row.AvatarFileName.Should().Be($"{UserId}.jpg");
        row.ProfileLastUpdated.Should().NotBeNull();
    }

    [Fact]
    public async Task Upload_ValidJpegWithExif_StripsMetadata()
    {
        await SeedUserAsync(avatarFileName: null);
        var source = EncodeJpegWithExif();
        (await Image.IdentifyAsync(new MemoryStream(source))).Metadata.ExifProfile
            .Should().NotBeNull(because: "the fixture must carry EXIF, or the assertion below proves nothing");

        var result = await _sut.UploadAvatarAsync(UserId, MakeFile(source, "face.jpg", "image/jpeg"));

        result.Success.Should().BeTrue();
        (await Image.IdentifyAsync(FullPath)).Metadata.ExifProfile.Should().BeNull();
    }

    [Fact]
    public async Task Upload_ValidPng_OverExistingSameNamedAvatar_ReplacesTheFiles()
    {
        // The new files use the same names as the old ones. Whatever deletes the old avatar must
        // run before the new files are written, never after.
        await SeedUserAsync(avatarFileName: $"{UserId}.jpg");
        var oldBytes = new byte[] { 1, 2, 3 };
        WriteAvatarFiles($"{UserId}.jpg", $"{UserId}_thumb.jpg", oldBytes);

        var result = await _sut.UploadAvatarAsync(UserId, MakeFile(Encode("png"), "face.png", "image/png"));

        result.Success.Should().BeTrue();
        (await Image.IdentifyAsync(FullPath)).Width.Should().Be(400);
        (await Image.IdentifyAsync(ThumbPath)).Width.Should().Be(100);
        (await LoadUserAsync()).AvatarFileName.Should().Be($"{UserId}.jpg");
    }

    [Fact]
    public async Task Upload_ValidPng_OverExistingDifferentlyNamedAvatar_DeletesTheOldFiles()
    {
        await SeedUserAsync(avatarFileName: "legacy.jpg");
        var oldBytes = new byte[] { 1, 2, 3 };
        WriteAvatarFiles("legacy.jpg", "legacy_thumb.jpg", oldBytes);

        var result = await _sut.UploadAvatarAsync(UserId, MakeFile(Encode("png"), "face.png", "image/png"));

        result.Success.Should().BeTrue();
        File.Exists(Path.Combine(AvatarsDir, "legacy.jpg")).Should().BeFalse();
        File.Exists(Path.Combine(AvatarsDir, "legacy_thumb.jpg")).Should().BeFalse();
        File.Exists(FullPath).Should().BeTrue();
        File.Exists(ThumbPath).Should().BeTrue();
        (await LoadUserAsync()).AvatarFileName.Should().Be($"{UserId}.jpg");
    }

    // ---------------------------------------------------------------- refused formats

    [Theory]
    [InlineData("tiff", "face.png", "image/png")]
    [InlineData("tiff", "face.jpg", "image/jpeg")]
    [InlineData("bmp", "face.png", "image/png")]
    [InlineData("bmp", "face.jpg", "image/jpeg")]
    [InlineData("gif", "face.png", "image/png")]
    [InlineData("gif", "face.jpg", "image/jpeg")]
    [InlineData("webp", "face.png", "image/png")]
    [InlineData("webp", "face.jpg", "image/jpeg")]
    public async Task Upload_NonJpegPngContentWithAllowedNameAndType_IsRefused_NothingWritten(
        string format, string fileName, string contentType)
    {
        await SeedUserAsync(avatarFileName: null);

        var result = await _sut.UploadAvatarAsync(UserId, MakeFile(Encode(format), fileName, contentType));

        result.Should().Be((false, (string?)null, (string?)RefusedMessage));
        Directory.GetFileSystemEntries(_webRoot).Should().BeEmpty(
            because: "a refused upload must not create files or folders");
        var row = await LoadUserAsync();
        row.AvatarFileName.Should().BeNull();
        row.ProfileLastUpdated.Should().BeNull();
    }

    // ---------------------------------------------------------------- R84

    [Theory]
    [InlineData("tiff")]    // a format the decode now refuses (BASE accepts it, so BASE fails here)
    [InlineData("garbage")] // not an image at all
    [InlineData("truncated-png")] // PNG signature, nothing after it
    public async Task Upload_Refused_LeavesTheExistingAvatarFilesAndRowUntouched(string payload)
    {
        await SeedUserAsync(avatarFileName: $"{UserId}.jpg");
        var oldFull = new byte[] { 10, 20, 30, 40 };
        var oldThumb = new byte[] { 50, 60, 70 };
        WriteAvatarFiles($"{UserId}.jpg", $"{UserId}_thumb.jpg", oldFull, oldThumb);
        var before = await LoadUserAsync();

        var result = await _sut.UploadAvatarAsync(UserId, MakeFile(RefusedPayload(payload), "face.png", "image/png"));

        result.Success.Should().BeFalse();
        result.FileName.Should().BeNull();
        result.Error.Should().Be(RefusedMessage);

        File.Exists(FullPath).Should().BeTrue(because: "R84: a refused upload must not delete the old avatar");
        File.Exists(ThumbPath).Should().BeTrue(because: "R84: a refused upload must not delete the old thumbnail");
        (await File.ReadAllBytesAsync(FullPath)).Should().Equal(oldFull);
        (await File.ReadAllBytesAsync(ThumbPath)).Should().Equal(oldThumb);

        var after = await LoadUserAsync();
        after.AvatarFileName.Should().Be(before.AvatarFileName);
        after.ProfileLastUpdated.Should().Be(before.ProfileLastUpdated);
    }

    // ---------------------------------------------------------------- helpers

    private async Task SeedUserAsync(string? avatarFileName)
    {
        _db.Users.Add(new AppUser
        {
            Id = UserId,
            CompanyId = CompanyId,
            Email = "ud01@test.local",
            DisplayName = "UD-01 User",
            AvatarFileName = avatarFileName,
            PasswordHash = new byte[] { 1 },
            PasswordSalt = new byte[] { 1 }
        });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
    }

    private async Task<AppUser> LoadUserAsync()
    {
        // A second context: the row as stored, not the entity the service tracked.
        await using var verify = new AppDbContext(_options);
        return await verify.Users.IgnoreQueryFilters().AsNoTracking().SingleAsync(u => u.Id == UserId);
    }

    private void WriteAvatarFiles(string fullName, string thumbName, byte[] fullBytes, byte[]? thumbBytes = null)
    {
        Directory.CreateDirectory(AvatarsDir);
        File.WriteAllBytes(Path.Combine(AvatarsDir, fullName), fullBytes);
        File.WriteAllBytes(Path.Combine(AvatarsDir, thumbName), thumbBytes ?? fullBytes);
    }

    private static FormFile MakeFile(byte[] bytes, string fileName, string contentType) =>
        new FormFile(new MemoryStream(bytes), 0, bytes.Length, "avatar", fileName)
        {
            Headers = new HeaderDictionary(),
            ContentType = contentType
        };

    private static byte[] RefusedPayload(string payload) => payload switch
    {
        "tiff" => Encode("tiff"),
        "garbage" => System.Text.Encoding.ASCII.GetBytes("this is definitely not an image"),
        "truncated-png" => new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A },
        _ => throw new ArgumentOutOfRangeException(nameof(payload), payload, null)
    };

    /// <summary>A small non-square image, encoded with ImageSharp's DEFAULT configuration (every format).</summary>
    private static byte[] Encode(string format)
    {
        using var image = new Image<Rgba32>(64, 48, new Rgba32(30, 140, 220, 255));
        using var ms = new MemoryStream();
        switch (format)
        {
            case "jpeg": image.SaveAsJpeg(ms); break;
            case "png": image.SaveAsPng(ms); break;
            case "tiff": image.SaveAsTiff(ms); break;
            case "bmp": image.SaveAsBmp(ms); break;
            case "gif": image.SaveAsGif(ms); break;
            case "webp": image.SaveAsWebp(ms); break;
            default: throw new ArgumentOutOfRangeException(nameof(format), format, null);
        }
        return ms.ToArray();
    }

    private static byte[] EncodeJpegWithExif()
    {
        using var image = new Image<Rgba32>(64, 48, new Rgba32(30, 140, 220, 255));
        var exif = new ExifProfile();
        exif.SetValue(ExifTag.Software, "ud01-test-software");
        image.Metadata.ExifProfile = exif;
        using var ms = new MemoryStream();
        image.SaveAsJpeg(ms, new JpegEncoder { Quality = 90 });
        return ms.ToArray();
    }
}

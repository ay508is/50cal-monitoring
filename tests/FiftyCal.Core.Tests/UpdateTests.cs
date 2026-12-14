using System.Security.Cryptography;
using System.Text;
using FiftyCal.Core.Update;

namespace FiftyCal.Core.Tests;

public sealed class UpdateTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "fiftycal-update-" + Guid.NewGuid().ToString("N"));
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public UpdateTests()
    {
        Directory.CreateDirectory(Feed);
    }

    private string Feed => Path.Combine(_root, "feed");
    private string Work => Path.Combine(_root, "work");
    private string PublicKey => Convert.ToBase64String(_key.ExportSubjectPublicKeyInfo());

    public void Dispose()
    {
        _key.Dispose();
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private UpdateManifest Publish(string version, byte[]? setup = null, Func<UpdateManifest, UpdateManifest>? tweak = null)
    {
        setup ??= Encoding.UTF8.GetBytes("setup " + version + new string('x', 1000));
        var file = $"FiftyCal-Setup-{version}.exe";
        File.WriteAllBytes(Path.Combine(Feed, file), setup);
        var m = new UpdateManifest
        {
            Version = version, File = file, Size = setup.Length, Sha256 = UpdateSignature.Sha256Hex(setup),
            PublishedUtc = DateTimeOffset.UtcNow, ReleaseUrl = "https://github.com/ay508is/50cal-monitoring/releases/tag/v" + version,
        };
        if (tweak is not null) m = tweak(m);
        File.WriteAllBytes(Path.Combine(Feed, UpdateFeed.ManifestName), UpdateSignature.CreateEnvelope(m, _key));
        return m;
    }

    private UpdateManager Manager(string current, DateTimeOffset? now = null, string? key = null)
    {
        var options = new UpdateOptions
        {
            FeedUrl = Feed, PublicKey = key ?? PublicKey, Directory = Work, AutoInstallIdle = TimeSpan.FromMinutes(10),
        };
        return new UpdateManager(options, UpdateVersion.Parse(current), now: now is null ? null : () => now.Value);
    }

    [Theory]
    [InlineData("v0.2.0", "0.2.0")]
    [InlineData("0.2", "0.2.0")]
    [InlineData("1.10.3-ci.5", "1.10.3")]
    public void ParsesVersions(string input, string expected) =>
        Assert.Equal(expected, UpdateVersion.Format(UpdateVersion.Parse(input)));

    [Fact]
    public void ComparesVersionsNumerically() =>
        Assert.True(UpdateVersion.Parse("0.10.0") > UpdateVersion.Parse("0.9.9"));

    [Fact]
    public void VerifiesSignedManifest()
    {
        var m = Publish("0.3.0");
        var bytes = File.ReadAllBytes(Path.Combine(Feed, UpdateFeed.ManifestName));
        Assert.Equal(m, UpdateSignature.Verify(bytes, PublicKey));
    }

    [Fact]
    public void RejectsWrongKey()
    {
        Publish("0.3.0");
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var bytes = File.ReadAllBytes(Path.Combine(Feed, UpdateFeed.ManifestName));
        Assert.Throws<UpdateVerificationException>(() =>
            UpdateSignature.Verify(bytes, Convert.ToBase64String(other.ExportSubjectPublicKeyInfo())));
    }

    [Fact]
    public void RejectsTamperedManifest()
    {
        Publish("0.3.0");
        var path = Path.Combine(Feed, UpdateFeed.ManifestName);
        var json = File.ReadAllText(path);
        var env = System.Text.Json.JsonDocument.Parse(json).RootElement;
        var manifest = Encoding.UTF8.GetString(Convert.FromBase64String(env.GetProperty("manifest").GetString()!));
        var forged = Convert.ToBase64String(Encoding.UTF8.GetBytes(manifest.Replace("0.3.0", "9.9.9")));
        var tampered = json.Replace(env.GetProperty("manifest").GetString()!, forged);
        Assert.Throws<UpdateVerificationException>(() => UpdateSignature.Verify(Encoding.UTF8.GetBytes(tampered), PublicKey));
    }

    [Fact]
    public void RejectsWithoutKey()
    {
        Publish("0.3.0");
        Assert.Throws<UpdateVerificationException>(() =>
            UpdateSignature.Verify(File.ReadAllBytes(Path.Combine(Feed, UpdateFeed.ManifestName)), ""));
    }

    [Theory]
    [InlineData(@"..\evil.exe")]
    [InlineData("setup.msi")]
    [InlineData("")]
    public void RejectsBadFileNames(string file)
    {
        Publish("0.3.0", tweak: m => m with { File = file });
        Assert.Throws<UpdateVerificationException>(() =>
            UpdateSignature.Verify(File.ReadAllBytes(Path.Combine(Feed, UpdateFeed.ManifestName)), PublicKey));
    }

    [Fact]
    public async Task DownloadsNewerVersionAndBecomesReady()
    {
        Publish("0.3.0");
        var mgr = Manager("0.2.0");
        mgr.OnStartup();
        Assert.Equal(UpdateState.Ready, await mgr.CheckAsync(CancellationToken.None));
        Assert.Equal("0.3.0", mgr.Status.AvailableVersion);
        Assert.True(File.Exists(Path.Combine(Work, "FiftyCal-Setup-0.3.0.exe")));

        // status.json читается окном.
        var status = UpdateStatus.TryRead(mgr.StatusPath);
        Assert.Equal(UpdateState.Ready, status!.State);
        Assert.Equal("0.2.0", status.CurrentVersion);
    }

    [Fact]
    public async Task SameOrOlderVersionIsUpToDate()
    {
        Publish("0.2.0");
        var mgr = Manager("0.2.0");
        Assert.Equal(UpdateState.UpToDate, await mgr.CheckAsync(CancellationToken.None));
        Assert.False(Directory.EnumerateFiles(Work, "*.exe").Any());
    }

    [Fact]
    public async Task NoReleaseYetIsUpToDate()
    {
        var mgr = Manager("0.2.0");
        Assert.Equal(UpdateState.UpToDate, await mgr.CheckAsync(CancellationToken.None));
    }

    [Fact]
    public async Task RejectsInstallerWithWrongHash()
    {
        var m = Publish("0.3.0");
        File.WriteAllBytes(Path.Combine(Feed, m.File), Encoding.UTF8.GetBytes("evil" + new string('x', (int)m.Size - 4)));
        var mgr = Manager("0.2.0");
        Assert.Equal(UpdateState.Failed, await mgr.CheckAsync(CancellationToken.None));
        Assert.Contains("SHA-256", mgr.Status.Message);
        Assert.False(File.Exists(Path.Combine(Work, m.File)));
        Assert.False(File.Exists(Path.Combine(Work, m.File + ".partial")));
    }

    [Fact]
    public async Task AutoInstallWaitsForNoGame()
    {
        var now = DateTimeOffset.UtcNow;
        Publish("0.3.0");
        var mgr = Manager("0.2.0", now);
        await mgr.CheckAsync(CancellationToken.None);
        Assert.False(mgr.ShouldAutoInstall(now - TimeSpan.FromMinutes(1)));
        Assert.True(mgr.ShouldAutoInstall(now - TimeSpan.FromMinutes(11)));
        Assert.True(mgr.ShouldAutoInstall(null));

        mgr.SetAutoInstall(false);
        Assert.False(mgr.ShouldAutoInstall(null));
        Assert.False(Manager("0.2.0", now).AutoInstall); // настройка сохраняется между перезапусками службы
    }

    [Fact]
    public async Task InstallLaunchesVerifiedSetupAndStartupConfirmsIt()
    {
        Publish("0.3.0");
        var mgr = Manager("0.2.0");
        await mgr.CheckAsync(CancellationToken.None);
        string? launched = null;
        mgr.Launch = (path, m) => { launched = path; return true; };

        await mgr.InstallAsync(manual: true, CancellationToken.None);
        Assert.Equal(Path.Combine(Work, "FiftyCal-Setup-0.3.0.exe"), launched);
        Assert.Equal(UpdateState.Installing, UpdateStatus.TryRead(mgr.StatusPath)!.State);

        // Установщик перезапустил службу уже новой версии.
        var after = Manager("0.3.0");
        after.OnStartup();
        Assert.Equal(UpdateState.Installed, after.Status.State);
        Assert.False(File.Exists(Path.Combine(Work, "FiftyCal-Setup-0.3.0.exe")));
    }

    [Fact]
    public async Task FailedInstallIsNotRetriedAutomatically()
    {
        Publish("0.3.0");
        var mgr = Manager("0.2.0");
        await mgr.CheckAsync(CancellationToken.None);
        mgr.Launch = (_, _) => true;
        await mgr.InstallAsync(manual: false, CancellationToken.None);

        // Служба перезапустилась, но версия старая: установка не удалась.
        var after = Manager("0.2.0");
        after.OnStartup();
        Assert.Equal(UpdateState.Failed, after.Status.State);
        Assert.Equal("0.3.0", after.Status.FailedVersion);
        await after.CheckAsync(CancellationToken.None);
        Assert.Equal(UpdateState.Ready, after.Status.State);
        Assert.False(after.ShouldAutoInstall(null));
    }

    [Fact]
    public async Task InstallRefusesSetupChangedAfterDownload()
    {
        Publish("0.3.0");
        var mgr = Manager("0.2.0");
        await mgr.CheckAsync(CancellationToken.None);
        File.AppendAllText(Path.Combine(Work, "FiftyCal-Setup-0.3.0.exe"), "!");
        var launched = false;
        mgr.Launch = (_, _) => launched = true;
        await mgr.InstallAsync(manual: true, CancellationToken.None);
        Assert.False(launched);
        Assert.Equal(UpdateState.Failed, mgr.Status.State);
    }

    [Fact]
    public async Task ForeignKeyDownloadsNothing()
    {
        Publish("0.3.0");
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var mgr = Manager("0.2.0", key: Convert.ToBase64String(other.ExportSubjectPublicKeyInfo()));
        Assert.Equal(UpdateState.Failed, await mgr.CheckAsync(CancellationToken.None));
        Assert.False(Directory.Exists(Work) && Directory.EnumerateFiles(Work, "*.exe").Any());
    }
}

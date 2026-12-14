using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FiftyCal.Core.Update;

/// <summary>
/// Описание релиза, подписанное ключом релизного workflow. Лежит в каждом релизе GitHub как <c>update.json</c>
/// в виде конверта <see cref="UpdateEnvelope"/>: подписанные байты манифеста плюс подпись, одним файлом,
/// чтобы манифест и подпись нельзя было получить от разных релизов.
/// </summary>
public sealed record UpdateManifest
{
    public const int CurrentSchema = 1;

    public int Schema { get; init; } = CurrentSchema;
    /// <summary>Версия программы в релизе, "0.2.0" (без "v").</summary>
    public string Version { get; init; } = "";
    /// <summary>Имя установщика в релизе, например FiftyCal-Setup-0.2.0.exe. Только имя файла, без пути.</summary>
    public string File { get; init; } = "";
    /// <summary>Прямая ссылка на установщик. null = рядом с update.json.</summary>
    public string? Url { get; init; }
    public long Size { get; init; }
    /// <summary>SHA-256 установщика, hex.</summary>
    public string Sha256 { get; init; } = "";
    public DateTimeOffset PublishedUtc { get; init; }
    /// <summary>Страница релиза на GitHub (что нового).</summary>
    public string? ReleaseUrl { get; init; }
    /// <summary>Короткий список изменений.</summary>
    public string? Notes { get; init; }
}

/// <summary>Файл update.json: манифест в base64 (подписываются именно эти байты) и подпись ECDSA P-256 / SHA-256.</summary>
public sealed record UpdateEnvelope
{
    public string Manifest { get; init; } = "";
    public string Signature { get; init; } = "";
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, UseStringEnumConverter = true)]
[JsonSerializable(typeof(UpdateManifest))]
[JsonSerializable(typeof(UpdateEnvelope))]
[JsonSerializable(typeof(UpdateStatus))]
[JsonSerializable(typeof(UpdatePreferences))]
[JsonSerializable(typeof(List<RelaunchEntry>))]
internal sealed partial class UpdateJsonContext : JsonSerializerContext;

public sealed class UpdateVerificationException(string message) : Exception(message);

/// <summary>Подпись и проверка update.json. Ключ: ECDSA P-256, открытый ключ в формате SubjectPublicKeyInfo (base64).</summary>
public static class UpdateSignature
{
    public static byte[] SerializeManifest(UpdateManifest manifest) =>
        JsonSerializer.SerializeToUtf8Bytes(manifest, UpdateJsonContext.Default.UpdateManifest);

    /// <summary>Подписывает манифест (используется тестами; релизный workflow делает то же самое в PowerShell).</summary>
    public static byte[] CreateEnvelope(UpdateManifest manifest, ECDsa key)
    {
        var bytes = SerializeManifest(manifest);
        var sig = key.SignData(bytes, HashAlgorithmName.SHA256);
        var env = new UpdateEnvelope { Manifest = Convert.ToBase64String(bytes), Signature = Convert.ToBase64String(sig) };
        return JsonSerializer.SerializeToUtf8Bytes(env, UpdateJsonContext.Default.UpdateEnvelope);
    }

    /// <summary>
    /// Разбирает update.json и проверяет подпись. Бросает <see cref="UpdateVerificationException"/>,
    /// если файл испорчен, подпись не сходится или манифест не годится к установке.
    /// </summary>
    public static UpdateManifest Verify(ReadOnlySpan<byte> envelopeJson, string publicKeyBase64)
    {
        if (string.IsNullOrWhiteSpace(publicKeyBase64))
            throw new UpdateVerificationException("В сборке нет ключа проверки обновлений");

        UpdateEnvelope? env;
        try
        {
            env = JsonSerializer.Deserialize(envelopeJson, UpdateJsonContext.Default.UpdateEnvelope);
        }
        catch (JsonException ex)
        {
            throw new UpdateVerificationException("update.json испорчен: " + ex.Message);
        }
        if (env is null || env.Manifest.Length == 0 || env.Signature.Length == 0)
            throw new UpdateVerificationException("update.json без манифеста или подписи");

        byte[] manifestBytes, sig;
        try
        {
            manifestBytes = Convert.FromBase64String(env.Manifest);
            sig = Convert.FromBase64String(env.Signature);
        }
        catch (FormatException)
        {
            throw new UpdateVerificationException("update.json: неверный base64");
        }

        using (var ecdsa = ECDsa.Create())
        {
            try
            {
                ecdsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKeyBase64.Trim()), out _);
            }
            catch (Exception ex) when (ex is FormatException or CryptographicException)
            {
                throw new UpdateVerificationException("Ключ проверки обновлений испорчен");
            }
            if (ecdsa.KeySize != 256 || !ecdsa.VerifyData(manifestBytes, sig, HashAlgorithmName.SHA256))
                throw new UpdateVerificationException("Подпись update.json не сходится: файл подменён или подписан чужим ключом");
        }

        UpdateManifest? m;
        try
        {
            m = JsonSerializer.Deserialize(manifestBytes, UpdateJsonContext.Default.UpdateManifest);
        }
        catch (JsonException ex)
        {
            throw new UpdateVerificationException("Манифест испорчен: " + ex.Message);
        }
        if (m is null) throw new UpdateVerificationException("Пустой манифест");
        Validate(m);
        return m;
    }

    private static void Validate(UpdateManifest m)
    {
        if (m.Schema > UpdateManifest.CurrentSchema)
            throw new UpdateVerificationException($"Манифест новой схемы {m.Schema}: нужна более новая программа, обновите вручную");
        if (!UpdateVersion.TryParse(m.Version, out _))
            throw new UpdateVerificationException("Неверная версия в манифесте: " + m.Version);
        if (m.File.Length == 0 || m.File != Path.GetFileName(m.File) || m.File.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || m.File.Contains("..") || !m.File.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            throw new UpdateVerificationException("Недопустимое имя файла в манифесте: " + m.File);
        if (m.Size <= 0 || m.Size > 2L * 1024 * 1024 * 1024)
            throw new UpdateVerificationException("Недопустимый размер в манифесте: " + m.Size);
        if (m.Sha256.Length != 64 || !m.Sha256.All(Uri.IsHexDigit))
            throw new UpdateVerificationException("Недопустимый SHA-256 в манифесте");
        if (m.Url is not null && (!Uri.TryCreate(m.Url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps))
            throw new UpdateVerificationException("Ссылка на установщик должна быть https: " + m.Url);
    }

    public static string Sha256Hex(Stream s) => Convert.ToHexString(SHA256.HashData(s));

    public static string Sha256Hex(ReadOnlySpan<byte> data) => Convert.ToHexString(SHA256.HashData(data));
}

/// <summary>Версии вида 1.2.3 (допускается префикс "v" и суффикс "-что-то", он отбрасывается).</summary>
public static class UpdateVersion
{
    public static bool TryParse(string? s, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(s)) return false;
        s = s.Trim();
        if (s.StartsWith('v') || s.StartsWith('V')) s = s[1..];
        var dash = s.IndexOfAny(['-', '+']);
        if (dash >= 0) s = s[..dash];
        if (!Version.TryParse(s, out var v) || v.Major < 0) return false;
        version = new Version(v.Major, Math.Max(0, v.Minor), Math.Max(0, v.Build));
        return true;
    }

    public static Version Parse(string s) =>
        TryParse(s, out var v) ? v : throw new FormatException("Неверная версия: " + s);

    /// <summary>Версия сборки (без четвёртой части).</summary>
    public static Version Of(System.Reflection.Assembly asm)
    {
        var v = asm.GetName().Version ?? new Version(0, 0, 0);
        return new Version(v.Major, Math.Max(0, v.Minor), Math.Max(0, v.Build));
    }

    public static string Format(Version v) => v.ToString(3);
}

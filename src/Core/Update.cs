using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Ludolog.Core;

/// <summary>Contenu de version.json, écrit et signé par tools/release.cs (même format : les deux doivent rester identiques).</summary>
record UpdateInfo(string Version, string Notes, string File, long Size, string Sha256, string Signature)
{
    public static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>Ce qui est signé : tous les champs, dans un ordre fixe. Les notes, seules à pouvoir contenir des retours à la ligne, sont à la fin.</summary>
    public byte[] SignedBytes() => Encoding.UTF8.GetBytes($"ludolog-update-v1\n{Version}\n{File}\n{Size}\n{Sha256}\n{Notes}");

    public bool IsValid(string publicKeyPem)
    {
        if (Version == null || Notes == null || File == null || Sha256 == null || Signature == null) return false;
        if (!Regex.IsMatch(Version, @"\A[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}\z") || !Regex.IsMatch(File, @"\A[A-Za-z0-9][A-Za-z0-9._-]*\.exe\z")
            || !Regex.IsMatch(Sha256, @"\A[0-9A-F]{64}\z") || Size is <= 0 or > 1L << 30) return false;
        using var key = ECDsa.Create();
        key.ImportFromPem(publicKeyPem);
        try { return key.VerifyData(SignedBytes(), Convert.FromBase64String(Signature), HashAlgorithmName.SHA256); }
        catch (FormatException) { return false; }
    }
}

/// <summary>Erreur dont le message est destiné à l'utilisateur.</summary>
class UpdateException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Recherche et installation des mises à jour. Seul un fichier signé avec la clé de l'auteur est accepté :
/// prendre le contrôle du site ne suffit pas à diffuser un faux Ludolog.
/// </summary>
static class Updater
{
    /// <summary>LUDOLOG_UPDATE_URL remplace l'adresse pour les tests ; la signature reste exigée.</summary>
    static readonly Uri Site = new(Environment.GetEnvironmentVariable("LUDOLOG_UPDATE_URL") is { Length: > 0 } u ? u : "https://needaname.fr/apps/ludolog/");

    static string Folder => Path.Combine(AppPaths.BaseDir, "update");

    public static Version Current { get; } = new(typeof(Updater).Assembly.GetName().Version!.ToString(3));

    static string PublicKey
    {
        get
        {
            using var reader = new StreamReader(typeof(Updater).Assembly.GetManifestResourceStream("update-key.pem")!);
            return reader.ReadToEnd();
        }
    }

    /// <summary>La version proposée par le site si elle est plus récente, sinon null.</summary>
    public static async Task<UpdateInfo?> Check()
    {
        UpdateInfo? info;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 64 * 1024 };
            info = JsonSerializer.Deserialize<UpdateInfo>(await http.GetStringAsync(new Uri(Site, "version.json")), UpdateInfo.Json);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            throw new UpdateException("Impossible de récupérer les informations de mise à jour. Vérifie ta connexion ou réessaie plus tard.", e);
        }
        catch (JsonException e) { throw new UpdateException("La réponse du site est illisible. Réessaie plus tard.", e); }
        if (info == null || !info.IsValid(PublicKey))
            throw new UpdateException("La mise à jour proposée par le site n'est pas signée par l'auteur de Ludolog. Elle a été ignorée.");
        return Version.Parse(info.Version) > Current ? info : null;
    }

    /// <summary>Télécharge l'installateur et vérifie qu'il est exactement celui qui a été signé.</summary>
    public static async Task<string> Download(UpdateInfo info, IProgress<double> progress, CancellationToken cancel)
    {
        string path = Path.Combine(Folder, info.File);
        try
        {
            CleanUp();
            Directory.CreateDirectory(Folder);
            using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            using var stalled = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            stalled.CancelAfter(30_000);
            using var response = await http.GetAsync(new Uri(Site, info.File), HttpCompletionOption.ResponseHeadersRead, stalled.Token);
            response.EnsureSuccessStatusCode();
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long done = 0;
            await using (var source = await response.Content.ReadAsStreamAsync(stalled.Token))
            await using (var target = File.Create(path))
            {
                var buffer = new byte[128 * 1024];
                int n;
                while ((n = await source.ReadAsync(buffer, stalled.Token)) > 0)
                {
                    stalled.CancelAfter(30_000); // abandon après 30 s sans rien recevoir, quelle que soit la durée totale
                    if ((done += n) > info.Size) break;
                    hash.AppendData(buffer, 0, n);
                    await target.WriteAsync(buffer.AsMemory(0, n), stalled.Token);
                    progress.Report((double)done / info.Size);
                }
            }
            if (done != info.Size || Convert.ToHexString(hash.GetHashAndReset()) != info.Sha256)
                throw new UpdateException("Le fichier téléchargé ne correspond pas à la version signée. Rien n'a été installé.");
            return path;
        }
        catch (Exception e)
        {
            CleanUp();
            if (cancel.IsCancellationRequested) throw new OperationCanceledException(cancel);
            if (e is HttpRequestException or OperationCanceledException or HttpIOException)
                throw new UpdateException("Le téléchargement a été interrompu. Rien n'a été installé.", e);
            throw;
        }
    }

    /// <summary>Lance l'installateur, qui ferme Ludolog, remplace ses fichiers et le rouvre.</summary>
    public static void Install(string path)
    {
        using var _ = Process.Start(new ProcessStartInfo(path, "/SILENT /NORESTART") { UseShellExecute = false });
    }

    /// <summary>Supprime l'installateur d'une mise à jour précédente.</summary>
    public static void CleanUp()
    {
        try { Directory.Delete(Folder, true); }
        catch (DirectoryNotFoundException) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* encore utilisé : prochaine fois */ }
    }
}

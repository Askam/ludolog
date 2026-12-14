// Prépare la version à mettre en ligne, dans le dossier release/ (lancé par .github/workflows/deploy.yml).
// Le numéro vient de <Version> dans Ludolog.csproj, les nouveautés de CHANGELOG.md.
//   dotnet run --file tools/release.cs
#:property PublishAot=false

using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

string root = Directory.GetCurrentDirectory();
if (!File.Exists(Path.Combine(root, "Ludolog.csproj"))) return Fail("Lance cette commande depuis le dossier du projet.");

string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
string keyFile = Path.Combine(home, ".ludolog", "cle-de-signature.pem");
string publicFile = Path.Combine(root, "assets", "update-key.pem");

string project = Path.Combine(root, "Ludolog.csproj");
string version = Regex.Match(File.ReadAllText(project), "<Version>(.*?)</Version>").Groups[1].Value;

// Options réservées aux tests : --test 9.9.9 donne un installateur séparé de la vraie application, --out change le dossier de sortie.
bool test = false, newKey = false;
string output = Path.Combine(root, "release");
for (int i = 0; i < args.Length; i++)
    if (args[i] == "--out" && i + 1 < args.Length) output = Path.GetFullPath(args[++i]);
    else if (args[i] == "--test" && i + 1 < args.Length) { test = true; version = args[++i]; }
    else if (args[i] == "--new-key") newKey = true;
    else return Fail($"Option inconnue : {args[i]}");

if (newKey)
{
    if (File.Exists(keyFile) || File.Exists(publicFile))
        return Fail("Une clé existe déjà. La remplacer empêcherait les versions installées de se mettre à jour.");
    using var created = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    Directory.CreateDirectory(Path.GetDirectoryName(keyFile)!);
    File.WriteAllText(keyFile, created.ExportPkcs8PrivateKeyPem());
    File.WriteAllText(publicFile, created.ExportSubjectPublicKeyInfoPem());
    Console.WriteLine($"Clé créée : {keyFile}\nSauvegarde-la, et ne la partage jamais.");
    return 0;
}

if (!Regex.IsMatch(version, @"\A[0-9]{1,5}\.[0-9]{1,5}\.[0-9]{1,5}\z")) return Fail($"Numéro de version invalide : « {version} ». Exemple : 0.2.0");
string[] notes = test ? ["Version de test"] : [.. File.ReadLines(Path.Combine(root, "CHANGELOG.md"))
    .SkipWhile(l => l.Trim() != "## " + version).Skip(1).TakeWhile(l => !l.StartsWith("## "))
    .Where(l => l.StartsWith("- ")).Select(l => l[2..].Trim())];
if (notes.Length == 0) return Fail($"Ajoute une partie « ## {version} » à CHANGELOG.md, avec une ligne « - … » par nouveauté.");

// Sur GitHub, la clé vient du secret LUDOLOG_SIGNING_KEY ; ici, du fichier.
string? privateKey = Environment.GetEnvironmentVariable("LUDOLOG_SIGNING_KEY");
if (string.IsNullOrWhiteSpace(privateKey))
{
    if (!File.Exists(keyFile)) return Fail($"Clé de signature introuvable : {keyFile}\nRemets-y ta sauvegarde.");
    privateKey = File.ReadAllText(keyFile);
}
Environment.SetEnvironmentVariable("LUDOLOG_SIGNING_KEY", null); // les programmes lancés ensuite n'ont pas à la connaître
using var key = ECDsa.Create();
key.ImportFromPem(privateKey);
using var expected = ECDsa.Create();
expected.ImportFromPem(File.ReadAllText(publicFile));
if (!key.ExportSubjectPublicKeyInfo().AsSpan().SequenceEqual(expected.ExportSubjectPublicKeyInfo()))
    return Fail("La clé de signature ne correspond pas à assets/update-key.pem.");

string work = Path.Combine(root, "obj", "release"), app = Path.Combine(work, "app");
if (Directory.Exists(work)) Directory.Delete(work, true);
if (Directory.Exists(output) && !test) Directory.Delete(output, true); // tout son contenu part sur le site
Directory.CreateDirectory(output);

// .NET est inclus : rien d'autre à installer chez l'utilisateur.
if (!Run("dotnet", "publish", project, "-c", "Release", "--self-contained", "true", $"-p:Version={version}", "-p:DebugType=none", "-o", app))
    return Fail("La compilation a échoué.");

// Inno Setup est récupéré comme un paquet NuGet : rien à installer sur ce PC non plus.
string tools = Path.Combine(root, "tools", "innosetup.proj");
if (!Run("dotnet", "restore", tools, $"-p:MSBuildProjectExtensionsPath={Path.Combine(work, "innosetup")}{Path.DirectorySeparatorChar}"))
    return Fail("Inno Setup n'a pas pu être téléchargé.");
string innoVersion = Regex.Match(File.ReadAllText(tools), @"Version=""\[(.+?)\]").Groups[1].Value;
string packages = Environment.GetEnvironmentVariable("NUGET_PACKAGES") ?? Path.Combine(home, ".nuget", "packages");
string iscc = Directory.GetFiles(Path.Combine(packages, "tools.innosetup", innoVersion), "ISCC.exe", SearchOption.AllDirectories)[0];
List<string> inno = ["/Qp", $"/DAppVersion={version}", $"/DSource={app}", $"/DOutput={output}", Path.Combine(root, "tools", "setup.iss")];
if (test) inno.Insert(0, "/DAppName=LudologTest");
if (!Run(iscc, [.. inno])) return Fail("La création de l'installateur a échoué.");

string setup = $"LudologSetup-{version}.exe", setupPath = Path.Combine(output, setup);
string sha;
using (var s = File.OpenRead(setupPath)) sha = Convert.ToHexString(SHA256.HashData(s));
var info = new Manifest(version, string.Join("\n", notes.Select(n => "• " + n)), setup, new FileInfo(setupPath).Length, sha, "");
info = info with { Signature = Convert.ToBase64String(key.SignData(info.SignedBytes(), HashAlgorithmName.SHA256)) };

string page = File.ReadAllText(Path.Combine(root, "tools", "page.html"))
    .Replace("{{version}}", version).Replace("{{file}}", setup).Replace("{{size}}", $"{info.Size / 1048576.0:0}")
    .Replace("{{notes}}", string.Concat(notes.Select(n => $"<li>{WebUtility.HtmlEncode(n)}</li>")));
File.WriteAllText(Path.Combine(output, "index.html"), page);
File.WriteAllText(Path.Combine(output, "version.json"), JsonSerializer.Serialize(info, Manifest.Json));
Console.WriteLine($"\nLudolog {version} est prêt dans {output}");
return 0;

static int Fail(string message) { Console.Error.WriteLine(message); return 1; }

static bool Run(string file, params string[] arguments)
{
    var start = new ProcessStartInfo(file) { UseShellExecute = false };
    foreach (string a in arguments) start.ArgumentList.Add(a);
    using var p = Process.Start(start)!;
    p.WaitForExit();
    return p.ExitCode == 0;
}

/// <summary>Même format que UpdateInfo dans src/Core/Update.cs : les deux doivent rester identiques.</summary>
record Manifest(string Version, string Notes, string File, long Size, string Sha256, string Signature)
{
    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    public byte[] SignedBytes() => Encoding.UTF8.GetBytes($"ludolog-update-v1\n{Version}\n{File}\n{Size}\n{Sha256}\n{Notes}");
}

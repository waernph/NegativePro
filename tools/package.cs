#:property PublishAot=false
// Packages NegativePro as ready-to-run downloads for people who are not developers.
// Runs on any OS:  dotnet run tools/package.cs [all|windows|mac|linux]
// Output in artifacts/:
//   NegativePro-Windows.zip              NegativePro.exe (one file) + instructions
//   NegativePro-macOS-AppleSilicon.zip   NegativePro.app + instructions
//   NegativePro-macOS-Intel.zip          NegativePro.app + instructions
//   NegativePro-Linux.tar.gz             NegativePro (one file) + installera.sh + instructions
//
// Archives are written by this script with Unix permissions so executables keep their
// execute bit (a zip made by Windows Explorer would lose it and the app would not start).

using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Text;

var root = FindRoot();
var target = (args.FirstOrDefault() ?? "all").ToLowerInvariant();
const string Version = "1.0.0";
var outDir = Path.Combine(root, "artifacts");
Directory.CreateDirectory(outDir);

if (target is "all" or "windows" or "win") PackageWindows();
if (target is "all" or "mac" or "macos") { PackageMac("arm64"); PackageMac("x64"); }
if (target is "all" or "linux" or "ubuntu") PackageLinux();
Directory.Delete(Path.Combine(outDir, "obj"), true);

void PackageWindows()
{
    var publish = Publish("win-x64", singleFile: true);
    var exe = Path.Combine(publish, "NegativePro.exe");
    File.Move(Path.Combine(publish, "NegativePro.App.exe"), exe);

    var zip = NewOutput("NegativePro-Windows.zip");
    using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
    {
        archive.CreateEntryFromFile(exe, "NegativePro/NegativePro.exe", CompressionLevel.Optimal);
        AddText(archive, "NegativePro/Läs mig först.txt", Texts.Windows, executable: false);
    }
    Done(zip);
}

void PackageMac(string arch)
{
    var rid = $"osx-{arch}";
    var publish = Publish(rid, singleFile: false);

    // Bundle layout: NegativePro.app/Contents/{Info.plist, MacOS/*, Resources/}
    var app = Path.Combine(outDir, "obj", rid, "NegativePro.app");
    var macos = Path.Combine(app, "Contents", "MacOS");
    Directory.CreateDirectory(Path.Combine(app, "Contents", "Resources"));
    CopyTree(publish, macos);
    File.WriteAllText(Path.Combine(app, "Contents", "Info.plist"), Texts.InfoPlist(Version), new UTF8Encoding(false));

    var exe = Path.Combine(macos, "NegativePro.App");
    // The SDK ad-hoc signs the apphost; Apple Silicon refuses to run unsigned binaries at all.
    if (!MachO.HasSignature(exe)) Console.WriteLine("   VARNING: huvudprogrammet saknar signatur – startar inte på Apple Silicon.");

    var zip = NewOutput($"NegativePro-macOS-{(arch == "arm64" ? "AppleSilicon" : "Intel")}.zip");
    using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
    {
        foreach (var file in Directory.EnumerateFiles(app, "*", SearchOption.AllDirectories).Order())
        {
            var name = "NegativePro.app/" + Path.GetRelativePath(app, file).Replace('\\', '/');
            var entry = archive.CreateEntryFromFile(file, name, CompressionLevel.Optimal);
            entry.ExternalAttributes = UnixAttributes(file == exe || MachO.IsMachO(file));
        }
        AddText(archive, "Läs mig först.txt", Texts.Mac, executable: false);
    }
    Done(zip);
}

void PackageLinux()
{
    var publish = Publish("linux-x64", singleFile: true);
    var exe = Path.Combine(publish, "NegativePro");
    File.Move(Path.Combine(publish, "NegativePro.App"), exe);

    var tgz = NewOutput("NegativePro-Linux.tar.gz");
    using (var fs = File.Create(tgz))
    using (var gz = new GZipStream(fs, CompressionLevel.Optimal))
    using (var tar = new TarWriter(gz, TarEntryFormat.Pax))
    {
        var dir = new PaxTarEntry(TarEntryType.Directory, "NegativePro/") { Mode = Exec };
        tar.WriteEntry(dir);
        AddTar(tar, "NegativePro/NegativePro", File.ReadAllBytes(exe), executable: true);
        AddTar(tar, "NegativePro/installera.sh", Encoding.UTF8.GetBytes(Texts.LinuxInstall.ReplaceLineEndings("\n")), executable: true);
        AddTar(tar, "NegativePro/Läs mig först.txt", Encoding.UTF8.GetBytes(Texts.Linux), executable: false);
    }
    Done(tgz);
}

string Publish(string rid, bool singleFile)
{
    var publish = Path.Combine(outDir, "obj", rid, "publish");
    if (Directory.Exists(publish)) Directory.Delete(publish, true);
    Console.WriteLine($"== Publicerar {rid} ...");
    var single = singleFile
        ? "-p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true"
        : "";
    Run("dotnet", $"publish \"{Path.Combine(root, "src", "NegativePro.App")}\" -c Release -r {rid} --self-contained true " +
                  $"-p:UseAppHost=true -p:DebugType=none -p:Version={Version} {single} -o \"{publish}\"");
    return publish;
}

string NewOutput(string name)
{
    var path = Path.Combine(outDir, name);
    if (File.Exists(path)) File.Delete(path);
    return path;
}

static void Done(string path) =>
    Console.WriteLine($"   Klar: {path} ({new FileInfo(path).Length / 1024 / 1024} MB)");

static void CopyTree(string from, string to)
{
    foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
    {
        var dest = Path.Combine(to, Path.GetRelativePath(from, file));
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        File.Copy(file, dest);
    }
}

static int UnixAttributes(bool executable) => (0x8000 | (executable ? 0b111_101_101 : 0b110_100_100)) << 16;

static void AddText(ZipArchive archive, string name, string text, bool executable)
{
    var entry = archive.CreateEntry(name);
    entry.ExternalAttributes = UnixAttributes(executable);
    using var w = new StreamWriter(entry.Open(), new UTF8Encoding(false));
    w.Write(text);
}

static void AddTar(TarWriter tar, string name, byte[] data, bool executable)
{
    var entry = new PaxTarEntry(TarEntryType.RegularFile, name)
    {
        Mode = executable ? Exec : UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead,
        ModificationTime = DateTimeOffset.Now,
        DataStream = new MemoryStream(data),
    };
    tar.WriteEntry(entry);
}

static void Run(string file, string arguments)
{
    using var p = Process.Start(new ProcessStartInfo(file, arguments) { UseShellExecute = false })!;
    p.WaitForExit();
    if (p.ExitCode != 0) throw new Exception($"{file} {arguments} misslyckades ({p.ExitCode})");
}

static string FindRoot()
{
    var dir = new DirectoryInfo(Directory.GetCurrentDirectory());
    while (dir != null && !File.Exists(Path.Combine(dir.FullName, "NegativePro.slnx"))) dir = dir.Parent;
    return dir?.FullName ?? throw new Exception("Kör från projektmappen (hittar inte NegativePro.slnx).");
}

partial class Program
{
    const UnixFileMode Exec = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                              UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                              UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
}

static class MachO
{
    const uint Magic64 = 0xFEEDFACF, Fat = 0xCAFEBABE, Fat64 = 0xCAFEBABF;

    public static bool IsMachO(string path)
    {
        using var fs = File.OpenRead(path);
        if (fs.Length < 4) return false;
        var b = new byte[4];
        fs.ReadExactly(b);
        var le = BitConverter.ToUInt32(b);
        var be = (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]);
        return le == Magic64 || be == Fat || be == Fat64;
    }

    // True if the (thin, 64-bit) binary has an LC_CODE_SIGNATURE load command.
    public static bool HasSignature(string path)
    {
        var b = File.ReadAllBytes(path);
        if (BitConverter.ToUInt32(b, 0) != Magic64) return false;
        var count = BitConverter.ToUInt32(b, 16);
        long off = 32;
        for (var i = 0; i < count && off + 8 <= b.Length; i++)
        {
            if (BitConverter.ToUInt32(b, (int)off) == 0x1D) return true;
            off += BitConverter.ToUInt32(b, (int)off + 4);
        }
        return false;
    }
}

static class Texts
{
    public static string InfoPlist(string version) => $"""
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key><string>NegativePro</string>
  <key>CFBundleDisplayName</key><string>NegativePro</string>
  <key>CFBundleIdentifier</key><string>se.negativepro.app</string>
  <key>CFBundleExecutable</key><string>NegativePro.App</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleVersion</key><string>{version}</string>
  <key>CFBundleShortVersionString</key><string>{version}</string>
  <key>CFBundleInfoDictionaryVersion</key><string>6.0</string>
  <key>LSMinimumSystemVersion</key><string>12.0</string>
  <key>NSHighResolutionCapable</key><true/>
  <key>NSPrincipalClass</key><string>NSApplication</string>
</dict>
</plist>
""";

    public const string Windows = """
NegativePro för Windows
=======================

1. Högerklicka på zip-filen och välj "Extrahera alla..." → "Extrahera".
   (Starta inte programmet direkt inifrån zip-filen.)
2. Lägg mappen NegativePro där du vill ha den, t.ex. i Dokument.
3. Dubbelklicka på NegativePro.exe.
4. Första gången kan en blå ruta dyka upp: "Windows skyddade datorn".
   Klicka på "Mer information" och sedan "Kör ändå".
5. Klart! Vill du ha en genväg: högerklicka på NegativePro.exe →
   "Visa fler alternativ" → "Skicka till" → "Skrivbord (skapa genväg)".

Första starten tar några sekunder extra.
(Varningen beror på att programmet inte är registrerat hos Microsoft – det är inte farligt.)
""";

    public const string Mac = """
NegativePro för Mac
===================

1. Dubbelklicka på zip-filen så packas den upp (har du läst detta är det redan gjort).
2. Dra "NegativePro" till mappen Program (Applications).
3. Första gången: dubbelklicka på NegativePro. Macen säger att appen inte kan
   kontrolleras – klicka "Klar" / "OK".
4. Öppna Systeminställningar → Integritet och säkerhet. Skrolla ner – där står
   att NegativePro blockerades. Klicka "Öppna ändå" och bekräfta med ditt lösenord.
5. Klart! Därefter startar appen som vanligt med dubbelklick.

Om Macen säger att appen är "skadad" och bör flyttas till papperskorgen:
  Öppna programmet Terminal (finns i Program → Verktygsprogram), klistra in
  raden nedan och tryck Retur:

      xattr -cr /Applications/NegativePro.app

  Starta sedan appen igen.

(Varningarna beror på att appen inte är registrerad hos Apple – den är inte farlig.)
""";

    public const string Linux = """
NegativePro för Linux (Ubuntu)
==============================

1. Högerklicka på NegativePro-Linux.tar.gz och välj "Extrahera" / "Packa upp här".
2. Öppna mappen NegativePro.
3. Högerklicka på installera.sh och välj "Kör som ett program".
   (Finns inte det valet: högerklicka i mappen → "Öppna i terminal",
   skriv  ./installera.sh  och tryck Retur.)
4. Klart! NegativePro finns nu bland dina program (tryck på Super-tangenten
   och skriv NegativePro). Mappen du packade upp kan du sedan ta bort.

Vill du bara prova utan att installera: öppna en terminal i mappen och skriv
  ./NegativePro
""";

    // Copies the program to ~/.local/opt and adds a menu entry. No sudo needed.
    public const string LinuxInstall = """
#!/bin/sh
set -e
here="$(cd "$(dirname "$0")" && pwd)"
dest="$HOME/.local/opt/negativepro"
apps="$HOME/.local/share/applications"
mkdir -p "$dest" "$apps"
cp "$here/NegativePro" "$dest/NegativePro"
chmod +x "$dest/NegativePro"
cat > "$apps/negativepro.desktop" <<EOF
[Desktop Entry]
Type=Application
Name=NegativePro
Comment=Konvertera filmnegativ
Exec="$dest/NegativePro" %F
Icon=camera-photo
Terminal=false
Categories=Graphics;Photography;
EOF
chmod +x "$apps/negativepro.desktop"
update-desktop-database "$apps" >/dev/null 2>&1 || true
if command -v notify-send >/dev/null 2>&1; then
  notify-send "NegativePro" "Installerat! Du hittar det bland dina program."
fi
echo "NegativePro är installerat. Du hittar det bland dina program."
""";
}

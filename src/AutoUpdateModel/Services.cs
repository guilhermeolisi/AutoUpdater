using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;

namespace AutoUpdaterModel;

public static class Services
{
    public const int ExpectedArgCount = 7;
    private const string BackupSuffix = ".update.bak";
    private static readonly string[] ReservedTopLevelNames = { "AutoUpdater", "Repository" };

    public static string? ProcessArg(
        string[] args,
        out Version? versionOld,
        out Version? versionNew,
        out string? manifestUrl,
        out string? folderToInstall,
        out string? emailToReportIssue,
        out string? nameProgram,
        out int callerPid,
        out bool relaunchCaller)
    {
        versionOld = versionNew = null;
        manifestUrl = folderToInstall = emailToReportIssue = nameProgram = null;
        callerPid = 0;
        // Compatível com chamadores antigos (7 args): relançar o host é o padrão.
        relaunchCaller = true;

        if (args.Length == 0)
            return "no argument";

        if (args.Length != ExpectedArgCount && args.Length != ExpectedArgCount + 1)
        {
            return $"It is necessary {ExpectedArgCount} arguments: " +
                   "old version; new version; manifest URL; folder to install; " +
                   "email to report issue; program name; caller process id" +
                   $" (optional {ExpectedArgCount + 1}th: relaunch caller 0/1)";
        }

        if (!Version.TryParse(args[0], out versionOld))
            return $"Old version is not in a valid format: '{args[0]}'";

        if (!Version.TryParse(args[1], out versionNew))
            return $"New version is not in a valid format: '{args[1]}'";

        manifestUrl = args[2];
        folderToInstall = args[3];
        emailToReportIssue = args[4];
        nameProgram = args[5];

        if (!int.TryParse(args[6], out callerPid) || callerPid < 0)
            return $"Caller process id is not a valid integer: '{args[6]}'";

        if (args.Length == ExpectedArgCount + 1)
        {
            string flag = args[7]?.Trim() ?? string.Empty;
            relaunchCaller = flag is "1" or "true" or "True";
        }

        return null;
    }

    /// <summary>
    /// Tokeniza uma linha de comando no formato usado pelo host
    /// (<c>"v0" "v1" ...</c>), de forma tolerante: uma aspa só fecha o token
    /// quando seguida de espaço ou fim de linha. Isso recupera argumentos
    /// emitidos por hosts legados que embrulhavam um caminho terminado em '\'
    /// (ex.: <c>"C:\app\"</c>), caso em que o CommandLineToArgvW do Windows
    /// trataria o <c>\"</c> como aspa escapada e corromperia a contagem.
    /// </summary>
    /// <param name="commandLine">Tipicamente <see cref="Environment.CommandLine"/>.</param>
    /// <param name="skipExecutable">Descarta o primeiro token (o executável).</param>
    public static string[] TokenizeArgsLenient(string? commandLine, bool skipExecutable = true)
    {
        if (string.IsNullOrEmpty(commandLine))
            return Array.Empty<string>();

        var tokens = new List<string>();
        int i = 0;
        int n = commandLine.Length;

        while (i < n)
        {
            while (i < n && char.IsWhiteSpace(commandLine[i]))
                i++;
            if (i >= n)
                break;

            if (commandLine[i] == '"')
            {
                i++; // abre aspas
                int start = i;
                // Avança até uma aspa que feche o token (seguida de espaço/fim).
                while (i < n && !(commandLine[i] == '"' && (i + 1 >= n || char.IsWhiteSpace(commandLine[i + 1]))))
                    i++;
                tokens.Add(commandLine.Substring(start, i - start));
                if (i < n)
                    i++; // consome a aspa de fechamento
            }
            else
            {
                int start = i;
                while (i < n && !char.IsWhiteSpace(commandLine[i]))
                    i++;
                tokens.Add(commandLine.Substring(start, i - start));
            }
        }

        if (skipExecutable && tokens.Count > 0)
            tokens.RemoveAt(0);

        return tokens.ToArray();
    }

    /// <summary>
    /// Replaces the contents of <paramref name="folderToInstall"/> with the contents of
    /// each zip in <paramref name="folderRepository"/>. The replacement is atomic with
    /// rollback on failure. The folder identified by <paramref name="folderToPreserve"/>
    /// (typically the running updater's own folder) is left untouched.
    /// </summary>
    public static string? ReplaceFiles(string? folderToInstall, string folderRepository, int os, string? folderToPreserve)
    {
        string[] zips = Directory.GetFiles(folderRepository, "*.zip");
        if (zips.Length == 0)
            return "The source file to be installed was not found";

        if (string.IsNullOrWhiteSpace(folderToInstall) && zips.Length > 1)
            return "Multiple zip files in repository and no install folder specified";

        foreach (var zipPath in zips)
        {
            string folder = string.IsNullOrWhiteSpace(folderToInstall)
                ? Path.Combine(Path.GetPathRoot(Directory.GetCurrentDirectory()) ?? "", Path.GetFileNameWithoutExtension(zipPath))
                : folderToInstall;

            string? error = AtomicReplace(zipPath, folder, folderRepository, os, folderToPreserve);
            if (!string.IsNullOrWhiteSpace(error))
                return error;
        }
        return null;
    }

    /// <summary>
    /// Replaces the contents of <paramref name="folder"/> with the contents of
    /// <paramref name="zipPath"/> atomically. If anything fails, the previous
    /// state is restored from on-disk backups. The <paramref name="folderToPreserve"/>
    /// (typically the running updater's own folder, if it lives inside <paramref name="folder"/>)
    /// and the repository folder are preserved untouched.
    /// </summary>
    private static string? AtomicReplace(string zipPath, string folder, string folderRepository, int os, string? folderToPreserve)
    {
        string staging = Path.Combine(folderRepository, "staging-" + Guid.NewGuid().ToString("N"));

        var backupFiles = new List<(string original, string backup)>();
        var backupDirs = new List<(string original, string backup)>();
        var newFiles = new List<string>();
        var newDirs = new List<string>();

        try
        {
            if (Directory.Exists(folder))
                CleanLeftoverBackups(folder);
            else
                Directory.CreateDirectory(folder);

            Console.Write("Unzipping the newest program files... ");
            Directory.CreateDirectory(staging);
            string? extractError = SafeExtract(zipPath, staging);
            if (!string.IsNullOrWhiteSpace(extractError))
            {
                Console.WriteLine();
                return extractError;
            }
            Console.WriteLine("done");

            string? validationError = ValidateStaging(staging);
            if (!string.IsNullOrWhiteSpace(validationError))
                return validationError;

            Console.Write("Backing up old program files... ");
            BackupExistingTopLevel(folder, folderToPreserve, folderRepository, backupFiles, backupDirs);
            Console.WriteLine("done");

            Console.Write("Installing new files... ");
            MoveStagingIntoFolder(staging, folder, newFiles, newDirs);
            Console.WriteLine("done");

            // O pacote portátil do macOS só traz o .dll, e o do próprio updater tem executável com outro nome que o do
            // zip (quem o libera é o AutoUpdaterHelp, ao iniciá-lo): sem o arquivo, não há permissão a dar.
            string executable = Path.Combine(folder, Path.GetFileNameWithoutExtension(zipPath));
            if (os != 0 && File.Exists(executable))
            {
                string? chmodError = Permission(executable);
                if (!string.IsNullOrWhiteSpace(chmodError))
                {
                    // Don't roll back: files are correctly in place. A failed chmod is recoverable
                    // by the user and rolling back would be more destructive than the chmod issue.
                    Console.ForegroundColor = ConsoleColor.Yellow;
                    Console.WriteLine("WARNING: " + chmodError);
                    Console.ResetColor();
                }
            }

            // Success — commit by deleting backups
            foreach (var (_, backup) in backupFiles)
                TryDeleteFile(backup);
            foreach (var (_, backup) in backupDirs)
                TryDeleteDirectory(backup);
            TryDeleteDirectory(staging);
            TryDeleteFile(zipPath);

            Console.ForegroundColor = ConsoleColor.Green;
            Console.WriteLine("Update is complete");
            Console.ResetColor();
            return null;
        }
        catch (Exception ex)
        {
            Console.WriteLine();
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine($"Error during install — rolling back: {ex.Message}");
            Console.ResetColor();
            Rollback(newFiles, newDirs, backupFiles, backupDirs, staging);
            return $"Install failed and was rolled back: {ex.Message}";
        }
    }

    private static string? ValidateStaging(string staging)
    {
        if (Directory.GetFileSystemEntries(staging).Length == 0)
            return "Extracted package is empty";

        foreach (var reserved in ReservedTopLevelNames)
        {
            string path = Path.Combine(staging, reserved);
            if (Directory.Exists(path) || File.Exists(path))
                return $"Refusing to install: package contains a top-level '{reserved}' entry, which is reserved by the updater";
        }
        return null;
    }

    private static void BackupExistingTopLevel(
        string folder,
        string? folderToPreserve,
        string folderRepository,
        List<(string original, string backup)> backupFiles,
        List<(string original, string backup)> backupDirs)
    {
        foreach (var file in Directory.GetFiles(folder))
        {
            if (file.EndsWith(BackupSuffix, StringComparison.OrdinalIgnoreCase))
                continue;
            string backup = file + BackupSuffix;
            File.Move(file, backup);
            backupFiles.Add((file, backup));
        }

        // NormalizeDir remove o separador final: AppContext.BaseDirectory (origem
        // de folderToPreserve) termina com '\', mas Directory.GetDirectories não.
        // Sem isso a pasta do próprio updater (folderToPreserve) não era
        // reconhecida, ia para *.update.bak junto com Repository\staging e o
        // passo seguinte falhava ("Could not find a part of the path ...staging").
        string? preserveFull = string.IsNullOrWhiteSpace(folderToPreserve) ? null : NormalizeDir(folderToPreserve);
        string repoFull = NormalizeDir(folderRepository);

        foreach (var dir in Directory.GetDirectories(folder))
        {
            string dirFull = NormalizeDir(dir);
            if (preserveFull is not null && string.Equals(dirFull, preserveFull, StringComparison.OrdinalIgnoreCase))
                continue;
            if (string.Equals(dirFull, repoFull, StringComparison.OrdinalIgnoreCase))
                continue;
            if (dir.EndsWith(BackupSuffix, StringComparison.OrdinalIgnoreCase))
                continue;
            string backup = dir + BackupSuffix;
            Directory.Move(dir, backup);
            backupDirs.Add((dir, backup));
        }
    }

    private static void MoveStagingIntoFolder(
        string staging,
        string folder,
        List<string> newFiles,
        List<string> newDirs)
    {
        foreach (var file in Directory.GetFiles(staging))
        {
            string target = Path.Combine(folder, Path.GetFileName(file));
            File.Move(file, target);
            newFiles.Add(target);
        }
        foreach (var dir in Directory.GetDirectories(staging))
        {
            string target = Path.Combine(folder, Path.GetFileName(dir));
            Directory.Move(dir, target);
            newDirs.Add(target);
        }
    }

    private static void Rollback(
        List<string> newFiles,
        List<string> newDirs,
        List<(string original, string backup)> backupFiles,
        List<(string original, string backup)> backupDirs,
        string staging)
    {
        foreach (var f in newFiles)
            TryDeleteFile(f);
        foreach (var d in newDirs)
            TryDeleteDirectory(d);

        foreach (var (orig, backup) in backupFiles)
        {
            try
            {
                if (File.Exists(backup))
                    File.Move(backup, orig);
            }
            catch { /* best-effort */ }
        }
        foreach (var (orig, backup) in backupDirs)
        {
            try
            {
                if (Directory.Exists(backup))
                    Directory.Move(backup, orig);
            }
            catch { /* best-effort */ }
        }

        TryDeleteDirectory(staging);
    }

    private static void CleanLeftoverBackups(string folder)
    {
        foreach (var file in Directory.GetFiles(folder))
        {
            if (file.EndsWith(BackupSuffix, StringComparison.OrdinalIgnoreCase))
                TryDeleteFile(file);
        }
        foreach (var dir in Directory.GetDirectories(folder))
        {
            if (dir.EndsWith(BackupSuffix, StringComparison.OrdinalIgnoreCase))
                TryDeleteDirectory(dir);
        }
    }

    /// <summary>
    /// Caminho absoluto sem separador final, para comparação estável entre
    /// origens que incluem (AppContext.BaseDirectory) ou não (Directory.*)
    /// a barra final.
    /// </summary>
    private static string NormalizeDir(string path)
        => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch { /* best-effort */ }
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        catch { /* best-effort */ }
    }

    private static string? SafeExtract(string zipPath, string destinationFolder)
    {
        string fullDestination = Path.GetFullPath(destinationFolder);
        if (!fullDestination.EndsWith(Path.DirectorySeparatorChar))
            fullDestination += Path.DirectorySeparatorChar;

        try
        {
            using ZipArchive archive = ZipFile.OpenRead(zipPath);
            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                string targetPath = Path.GetFullPath(Path.Combine(fullDestination, entry.FullName));
                if (!targetPath.StartsWith(fullDestination, StringComparison.OrdinalIgnoreCase))
                    return $"Zip entry escapes destination folder (Zip Slip): '{entry.FullName}'";

                bool isDirectory = string.IsNullOrEmpty(entry.Name);
                if (isDirectory)
                {
                    Directory.CreateDirectory(targetPath);
                    continue;
                }

                string? targetDir = Path.GetDirectoryName(targetPath);
                if (!string.IsNullOrEmpty(targetDir))
                    Directory.CreateDirectory(targetDir);

                entry.ExtractToFile(targetPath, overwrite: true);
            }
        }
        catch (Exception e)
        {
            return $"Problem trying to unzip file. Try to do it manually. Path file: {zipPath}{Environment.NewLine}{e.Message}";
        }

        return null;
    }

    public static int CheckOS()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return 0;
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux)) return 1;
        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX)) return 2;
        return -1;
    }

    /// <summary>
    /// Caminho do assembly gerenciado (.dll) de um app .NET distribuído.
    /// </summary>
    public static string AppDllPath(string folder, string appName)
        => Path.Combine(folder, appName + ".dll");

    /// <summary>
    /// Monta o <see cref="ProcessStartInfo"/> para iniciar um app .NET distribuído.
    /// No macOS (os == 2) há dois pacotes: o autocontido traz o executável, que é aberto direto; o portátil só traz
    /// o .dll, aberto via "dotnet &lt;dll&gt;".
    /// Windows (0) usa o apphost ".exe" e Linux (1) o apphost sem extensão.
    /// </summary>
    /// <param name="dotnetPath">
    /// Caminho do dotnet para o pacote portátil do macOS; null usa "dotnet" pelo PATH. Ver <see cref="CurrentDotnetPath"/>.
    /// </param>
    public static ProcessStartInfo BuildAppStartInfo(string folder, string appName, int os, string? arguments, string? dotnetPath = null)
    {
        string args = arguments ?? string.Empty;

        if (os == 2 && !IsStandaloneOnMacOS(folder, appName))
        {
            string dll = AppDllPath(folder, appName);
            string dllArg = "\"" + dll + "\"";
            return new ProcessStartInfo
            {
                FileName = dotnetPath ?? "dotnet",
                Arguments = string.IsNullOrEmpty(args) ? dllArg : dllArg + " " + args,
                UseShellExecute = false,
            };
        }

        string exe = os == 0
            ? Path.Combine(folder, appName + ".exe")
            : Path.Combine(folder, appName);

        return new ProcessStartInfo
        {
            FileName = exe,
            Arguments = args,
            // No macOS o shell abriria o executável pelo "open", noutra janela.
            UseShellExecute = os != 2,
        };
    }

    /// <summary>True quando a pasta tem o executável do pacote autocontido do macOS.</summary>
    public static bool IsStandaloneOnMacOS(string folder, string appName)
        => File.Exists(Path.Combine(folder, appName));

    /// <summary>
    /// Caminho do dotnet que executa este processo, ou null quando o processo é um executável próprio. O runtime que a
    /// extensão do VS Code instala fica em ~/.dotnet, fora do PATH: chamar "dotnet" pelo nome falharia.
    /// </summary>
    public static string? CurrentDotnetPath() => DotnetPathOf(Environment.ProcessPath);

    public static string? DotnetPathOf(string? processPath)
        => Path.GetFileNameWithoutExtension(processPath) == "dotnet" ? processPath : null;

    /// <summary>
    /// Dá permissão de execução ao arquivo, fora do Windows: um zip criado no Windows não a guarda.
    /// </summary>
    public static void EnsureExecutable(string file)
    {
        if (OperatingSystem.IsWindows() || !File.Exists(file))
            return;
        File.SetUnixFileMode(file, File.GetUnixFileMode(file) | UnixFileMode.UserExecute);
    }

    private static string? Permission(string fileExecute)
    {
        if (!RunChmod700(fileExecute))
        {
            return "An error was returned while trying to grant execute permission. " +
                   "Try to do it manually before continuing the upgrade. Path file: " + fileExecute;
        }
        return null;
    }

    private static bool RunChmod700(string fileExecute)
    {
        try
        {
            using Process? process = Process.Start(new ProcessStartInfo
            {
                FileName = "chmod",
                ArgumentList = { "700", fileExecute },
                UseShellExecute = false,
                CreateNoWindow = true
            });
            if (process is null) return false;
            process.WaitForExit();
            return process.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }
}

using System.IO.Compression;
using AutoUpdaterModel;
using Xunit;

namespace AutoUpdater.Tests;

/// <summary>
/// Os dois pacotes do macOS: o portatil, aberto pelo "dotnet", e o autocontido, so para chip Apple.
/// </summary>
public class MacOsPackageTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("autoupdater-mac-").FullName;

    public void Dispose() => Directory.Delete(folder, true);

    [Theory]
    [InlineData("macos", "arm64", "/Users/u/.dotnet/dotnet", "macos-arm64")]
    [InlineData("macos", "arm64", "/Users/u/Sindarin/Sindarin", "macos-arm64-standalone")]
    [InlineData("macos", "arm64", null, "macos-arm64")]
    [InlineData("macos", "x64", "/usr/local/share/dotnet/dotnet", "macos-x64")]
    [InlineData("macos", "x64", "/Users/u/Sindarin/Sindarin", "macos-x64")]
    [InlineData("linux", "x64", "/home/u/Sindarin/Sindarin", "linux-x64")]
    [InlineData("linux", "arm64", "/home/u/Sindarin/Sindarin", "linux-arm64")]
    public void ForProcess_separates_the_portable_and_the_standalone_package(string os, string arch, string? process, string expected)
    {
        string key = OsKey.ForProcess(os, arch, process);

        Assert.Equal(expected, key);
        Assert.True(OsKey.IsValidKey(key));
    }

    [Fact]
    public void Portable_package_uses_the_given_dotnet()
    {
        File.WriteAllText(Path.Combine(folder, "Sindarin.dll"), "");

        var psi = Services.BuildAppStartInfo(folder, "Sindarin", 2, "\"a\"", "/Users/u/.dotnet/dotnet");

        Assert.Equal("/Users/u/.dotnet/dotnet", psi.FileName);
        Assert.Equal($"\"{Path.Combine(folder, "Sindarin.dll")}\" \"a\"", psi.Arguments);
        Assert.False(psi.UseShellExecute);
    }

    [Fact]
    public void Standalone_package_runs_its_own_executable()
    {
        File.WriteAllText(Path.Combine(folder, "Sindarin.dll"), "");
        File.WriteAllText(Path.Combine(folder, "Sindarin"), "");

        var psi = Services.BuildAppStartInfo(folder, "Sindarin", 2, "\"a\"", "/Users/u/.dotnet/dotnet");

        Assert.Equal(Path.Combine(folder, "Sindarin"), psi.FileName);
        Assert.Equal("\"a\"", psi.Arguments);
        Assert.False(psi.UseShellExecute);
    }

    [Theory]
    [InlineData("/Users/u/.dotnet/dotnet", "/Users/u/.dotnet/dotnet")]
    [InlineData("/Users/u/Sindarin/Sindarin", null)]
    [InlineData(null, null)]
    public void DotnetPathOf_returns_only_a_dotnet_host(string? process, string? expected)
        => Assert.Equal(expected, Services.DotnetPathOf(process));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReplaceFiles_grants_permission_only_when_the_package_has_the_executable(bool standalone)
    {
        if (OperatingSystem.IsWindows())
            return;
        string install = Directory.CreateDirectory(Path.Combine(folder, "install")).FullName;
        string repository = Directory.CreateDirectory(Path.Combine(folder, "repository")).FullName;
        string content = Directory.CreateDirectory(Path.Combine(folder, "content")).FullName;
        File.WriteAllText(Path.Combine(content, "Sindarin.dll"), "");
        if (standalone)
            File.WriteAllText(Path.Combine(content, "Sindarin"), "");
        ZipFile.CreateFromDirectory(content, Path.Combine(repository, "Sindarin.zip"));

        TextWriter console = Console.Out;
        using var output = new StringWriter();
        string? error;
        try
        {
            Console.SetOut(output);
            error = Services.ReplaceFiles(install, repository, 2, folderToPreserve: null);
        }
        finally
        {
            Console.SetOut(console);
        }

        Assert.Null(error);
        Assert.DoesNotContain("WARNING", output.ToString());
        Assert.Contains("Update is complete", output.ToString());
        if (standalone)
            Assert.True(File.GetUnixFileMode(Path.Combine(install, "Sindarin")).HasFlag(UnixFileMode.UserExecute));
    }

    [Fact]
    public void EnsureExecutable_adds_the_execute_permission()
    {
        if (OperatingSystem.IsWindows())
            return;
        string file = Path.Combine(folder, "AutoUpdaterConsole");
        File.WriteAllText(file, "");
        File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);

        Services.EnsureExecutable(file);

        Assert.True(File.GetUnixFileMode(file).HasFlag(UnixFileMode.UserExecute));
    }
}

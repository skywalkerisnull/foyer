using System.Diagnostics;

namespace Foyer.Tests;

/// <summary>What scripts/tests-on-github.sh looks for before it pushes: a word of the private list, wherever it is. The words here are made up, and so is where it pushes to.</summary>
public sealed class PrivateWordsTests : IDisposable
{
    private const string Word = "plonkberry";
    /// <summary>A number on the list too. Git itself writes it over a new file of that many lines.</summary>
    private const int Number = 37;

    private readonly DirectoryInfo at = Directory.CreateTempSubdirectory("foyer-words-");
    private string Here => Path.Combine(at.FullName, "here");

    public PrivateWordsTests()
    {
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "Foyer.slnx"))) root = Path.GetDirectoryName(root)!;
        Directory.CreateDirectory(Path.Combine(Here, "scripts"));
        File.Copy(Path.Combine(root, "scripts", "tests-on-github.sh"), Path.Combine(Here, "scripts", "tests-on-github.sh"));
        File.WriteAllText(Path.Combine(at.FullName, "words"), $"{Word}\n\\b{Number}\\b\n");
        // GitHub, where every run ends well at once.
        var gh = Path.Combine(Directory.CreateDirectory(Path.Combine(at.FullName, "bin")).FullName, "gh");
        File.WriteAllText(gh, """
            #!/bin/sh
            case "$*" in
              "repo view"*) echo nobody/nothing ;;
              "run list"*) echo 1 ;;
              "run download"*) exit 1 ;;
              *"--json status"*) echo completed ;;
              *"--json conclusion"*) echo success ;;
            esac
            """);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(gh, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        Git("init", "-q", "-b", "main");
        Git("init", "-q", "--bare", "../there");
        Git("remote", "add", "origin", "../there");
        Commit("The first");
        Git("push", "-q", "origin", "main");
        Git("checkout", "-q", "-b", "work");
    }

    public void Dispose()
    {
        foreach (var file in at.EnumerateFiles("*", SearchOption.AllDirectories)) file.Attributes = FileAttributes.Normal;
        at.Delete(recursive: true);
    }

    private (int Ended, string Said) Run(string program, params string[] arguments)
    {
        var start = new ProcessStartInfo(program, arguments) { WorkingDirectory = Here, RedirectStandardOutput = true, RedirectStandardError = true };
        start.Environment["PATH"] = Path.Combine(at.FullName, "bin") + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");
        start.Environment["FOYER_PRIVATE_WORDS"] = Path.Combine(at.FullName, "words");
        // Nothing of whoever runs this.
        (start.Environment["GIT_CONFIG_GLOBAL"], start.Environment["GIT_CONFIG_NOSYSTEM"]) = ("/dev/null", "1");
        foreach (var who in new[] { "AUTHOR", "COMMITTER" }) (start.Environment[$"GIT_{who}_NAME"], start.Environment[$"GIT_{who}_EMAIL"]) = ("Alex", "alex@example.com");
        using var ran = Process.Start(start)!;
        var wrong = ran.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        var said = ran.StandardOutput.ReadToEnd();
        ran.WaitForExit();
        return (ran.ExitCode, said + wrong.Result);
    }

    private void Git(params string[] arguments)
    {
        var (ended, said) = Run("git", arguments);
        Assert.True(ended == 0, said);
    }

    private void Commit(string message)
    {
        Git("add", "-A");
        Git("commit", "-q", "-m", message);
    }

    private void Write(string name, params string[] lines) => File.WriteAllLines(Path.Combine(Here, name), lines);

    /// <summary>As many lines as the number on the list.</summary>
    private static string[] Lines() => [.. Enumerable.Repeat("line", Number)];

    private void IsPushed()
    {
        var (ended, said) = Run("bash", "scripts/tests-on-github.sh");
        Assert.True(ended == 0, said);
        Assert.Contains("Pushed ", said, StringComparison.Ordinal);
        Git("--git-dir=../there", "rev-parse", "--verify", "-q", "try/work");
    }

    private void IsRefused(string shown)
    {
        var (ended, said) = Run("bash", "scripts/tests-on-github.sh");
        Assert.Equal(1, ended);
        Assert.Contains("Not pushed: the lines above have words from the private list.", said, StringComparison.Ordinal);
        Assert.Contains(shown, said, StringComparison.Ordinal);
        Assert.NotEqual(0, Run("git", "--git-dir=../there", "rev-parse", "--verify", "-q", "try/work").Ended);
    }

    /// <summary>How many lines git counts is nobody's word.</summary>
    [Fact]
    public void Gits_own_numbers_over_a_change_are_passed_over()
    {
        Write("new.txt", Lines());
        Commit("A file of so many lines");
        IsPushed();
    }

    [Fact]
    public void A_word_after_gits_numbers_is_found()
    {
        // Git says there what a change is under: a line of the file that isn't changed itself. Main has this one, so it's found nowhere else.
        Write("code.txt", $"void {Word}()", "  one", "  two");
        Commit("With it");
        Git("push", "-q", "origin", "work:main");
        Write("code.txt", $"void {Word}()", "  one", "  three");
        Commit("Changed below it");
        IsRefused($"@@ void {Word}()");
    }

    [Theory]
    [InlineData("@@ -0,0 +1,37 @@")]
    [InlineData("@@ -1 +1 @@ plonkberry")]
    public void A_line_of_a_file_that_only_looks_like_gits_is_read(string line)
    {
        Write("patch.txt", line);
        Commit("A patch");
        IsRefused("+" + line);
    }

    [Theory]
    [InlineData("Made of plonkberry")]
    [InlineData("@@ -0,0 +1,37 @@")]
    public void A_word_in_a_message_is_found(string message)
    {
        Write("new.txt", "line");
        Commit(message);
        IsRefused(message);
    }

    [Fact]
    public void A_word_in_a_files_name_is_found()
    {
        Write($"{Word}.txt", "line");
        Commit("A file");
        IsRefused($"b/{Word}.txt");
    }

    [Fact]
    public void A_word_that_was_taken_out_again_is_found()
    {
        Write("new.txt", Word);
        Commit("A file");
        Write("new.txt", "line");
        Commit("Without it");
        IsRefused("+" + Word);
    }
}

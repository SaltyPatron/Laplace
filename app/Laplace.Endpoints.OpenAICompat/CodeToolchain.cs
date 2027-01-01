using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Laplace.Engine.Core;

namespace Laplace.Endpoints.OpenAICompat;

internal static partial class CodeToolchain
{
    private static readonly TimeSpan CompileTimeout = TimeSpan.FromSeconds(30);
    private const int DiagnosticLimit = 16 * 1024;

    internal sealed record Receipt(
        string Modality,
        string Tool,
        bool ToolAvailable,
        bool SyntaxComplete,
        bool Verified,
        bool TimedOut,
        int ExitCode,
        ulong AstNodeCount,
        ulong ErrorNodeCount,
        ulong MissingNodeCount,
        string Stdout,
        string Stderr,
        string CheckKind = "syntax",
        string TransportStatus = "completed",
        long ElapsedMs = 0)
    {
        public string CanonicalJson => JsonSerializer.Serialize(new
        {
            schema = "laplace.code-toolchain/v2",
            modality = Modality,
            check_kind = CheckKind,
            tool = Tool,
            tool_available = ToolAvailable,
            transport_status = TransportStatus,
            elapsed_ms = ElapsedMs,
            syntax_complete = SyntaxComplete,
            verified = Verified,
            timed_out = TimedOut,
            exit_code = ExitCode,
            ast_node_count = AstNodeCount,
            tree_sitter_error_nodes = ErrorNodeCount,
            tree_sitter_missing_nodes = MissingNodeCount,
            stdout = Stdout,
            stderr = Stderr,
        });
    }

    internal static string ClassifyBuiltinCheckKind(string modality) => modality switch
    {
        "rust" or "go" or "java" or "c-sharp" or "cuda" or "llvm" or "nasm" or "asm" => "build",
        _ => "syntax",
    };

    private sealed record Invocation(
        string Tool,
        string FileName,
        IReadOnlyList<string> Arguments,
        string? BootstrapFileName = null,
        string? BootstrapContents = null,
        IReadOnlyList<string>? BootstrapArguments = null);

    public static async Task<Receipt> VerifyAsync(
        string source,
        string modality,
        GrammarAstDiagnostics syntax,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(modality);

        if (string.Equals(modality, "json", StringComparison.Ordinal))
        {
            var jsonSw = Stopwatch.StartNew();
            try
            {
                using var _ = JsonDocument.Parse(source);
                jsonSw.Stop();
                return CompleteReceipt(modality, "System.Text.Json", true, syntax,
                    timedOut: false, exitCode: 0, stdout: "", stderr: "",
                    transportStatus: "completed", elapsedMs: jsonSw.ElapsedMilliseconds);
            }
            catch (JsonException ex)
            {
                jsonSw.Stop();
                return CompleteReceipt(modality, "System.Text.Json", true, syntax,
                    timedOut: false, exitCode: 1, stdout: "", stderr: Trim(ex.Message),
                    transportStatus: "completed", elapsedMs: jsonSw.ElapsedMilliseconds);
            }
        }

        var invocation = ResolveInvocation(source, modality);
        if (invocation is null)
            return CompleteReceipt(modality, "", false, syntax,
                timedOut: false, exitCode: 127, stdout: "",
                stderr: $"No compile/syntax verifier is governed for modality '{modality}'.",
                transportStatus: "tool_unavailable", elapsedMs: 0);

        var work = Path.Combine(Path.GetTempPath(), "laplace-code", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(work, invocation.FileName), source, Encoding.UTF8, ct);
            if (invocation.BootstrapFileName is { } bootstrapName
                && invocation.BootstrapContents is { } bootstrapContents)
            {
                await File.WriteAllTextAsync(
                    Path.Combine(work, bootstrapName), bootstrapContents, Encoding.UTF8, ct);
                if (invocation.BootstrapArguments is { Count: > 0 } bootstrapArgs)
                {
                    var prepared = await RunAsync(invocation.Tool, bootstrapArgs, work, ct);
                    if (!prepared.ToolAvailable || prepared.TimedOut || prepared.ExitCode != 0)
                        return CompleteReceipt(modality, invocation.Tool, prepared.ToolAvailable,
                            syntax, prepared.TimedOut, prepared.ExitCode,
                            prepared.Stdout, prepared.Stderr,
                            prepared.TransportStatus, prepared.ElapsedMs);
                }
            }

            var result = await RunAsync(invocation.Tool, invocation.Arguments, work, ct);
            return CompleteReceipt(modality, invocation.Tool, result.ToolAvailable,
                syntax, result.TimedOut, result.ExitCode, result.Stdout, result.Stderr,
                result.TransportStatus, result.ElapsedMs);
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); } catch (Exception cleanupFailure) when (cleanupFailure is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception) { Laplace.Ops.LaplaceLogging.LogWarning(typeof(CodeToolchain), cleanupFailure, "Tool work/process cleanup failed."); }
        }
    }

    private static Receipt CompleteReceipt(
        string modality,
        string tool,
        bool toolAvailable,
        GrammarAstDiagnostics syntax,
        bool timedOut,
        int exitCode,
        string stdout,
        string stderr,
        string transportStatus = "completed",
        long elapsedMs = 0)
    {
        bool verified = toolAvailable && syntax.SyntaxComplete && !timedOut && exitCode == 0;
        if (!syntax.SyntaxComplete)
        {
            string treeDiagnostic =
                $"Tree-sitter rejected complete syntax: root_has_error={syntax.RootHasError}, " +
                $"error_nodes={syntax.ErrorNodeCount}, missing_nodes={syntax.MissingNodeCount}.";
            stderr = string.IsNullOrWhiteSpace(stderr)
                ? treeDiagnostic
                : treeDiagnostic + "\n" + stderr;
        }
        return new Receipt(
            modality, tool, toolAvailable, syntax.SyntaxComplete, verified, timedOut, exitCode,
            syntax.AstNodeCount, syntax.ErrorNodeCount, syntax.MissingNodeCount,
            Trim(stdout), Trim(stderr),
            ClassifyBuiltinCheckKind(modality), transportStatus, elapsedMs);
    }

    /// <summary>The file name a candidate of this modality is checked under, and recorded under: the name its
    /// toolchain and its Engine recipe both read it by. Null when no verifier is governed for the modality.</summary>
    internal static string? CandidateFileName(string source, string modality)
        => modality == "json" ? "candidate.json" : ResolveInvocation(source, modality)?.FileName;

    private static string? ResolveWindowsIcx()
    {
        const string path = @"C:\Program Files (x86)\Intel\oneAPI\compiler\latest\bin\icx.exe";
        return OperatingSystem.IsWindows() && File.Exists(path) ? path : null;
    }

    private static string? ResolveWindowsPy()
    {
        const string path = @"C:\Windows\py.exe";
        return OperatingSystem.IsWindows() && File.Exists(path) ? path : null;
    }

    internal static bool TryBuildOodaVerifyCommand(string filePath, string modality, out string verifyCmd)
    {
        string p = filePath.Replace('\\', '/');
        verifyCmd = modality switch
        {
            "c" => ResolveWindowsIcx() is { } icx
                ? $"\"{icx.Replace('\\', '/')}\" /clang:-std=c17 /clang:-Wall /clang:-Wextra /clang:-Werror=return-type /clang:-fsyntax-only \"{p}\""
                : $"cc -std=c17 -Wall -Wextra -Werror=return-type -fsyntax-only \"{p}\"",
            "cpp" => ResolveWindowsIcx() is { } icxCpp
                ? $"\"{icxCpp.Replace('\\', '/')}\" /clang:-x /clang:c++ /clang:-std=c++20 /clang:-Wall /clang:-Wextra /clang:-Werror=return-type /clang:-fsyntax-only \"{p}\""
                : $"c++ -std=c++20 -Wall -Wextra -Werror=return-type -fsyntax-only \"{p}\"",
            "python" => ResolveWindowsPy() is { } py
                ? $"\"{py.Replace('\\', '/')}\" -3 -I -m py_compile \"{p}\""
                : $"python3 -I -m py_compile \"{p}\"",
            "javascript" => $"node --check \"{p}\"",
            "bash" => $"bash -n \"{p}\"",
            "rust" => $"rustc --edition=2021 --crate-type=lib \"{p}\" -o \"{p}.rlib\"",
            "go" => $"go tool compile \"{p}\"",
            _ => "",
        };
        return verifyCmd.Length > 0;
    }

    private static Invocation? ResolveInvocation(string source, string modality) => modality switch
    {
        "python" => ResolveWindowsPy() is { } py
            ? new(py, "candidate.py", ["-3", "-I", "-m", "py_compile", "candidate.py"])
            : new("python3", "candidate.py", ["-I", "-m", "py_compile", "candidate.py"]),
        "c" => ResolveWindowsIcx() is { } icx
            ? new(icx, "candidate.c", ["/clang:-std=c17", "/clang:-Wall", "/clang:-Wextra", "/clang:-Werror=return-type", "/clang:-fsyntax-only", "candidate.c"])
            : new("cc", "candidate.c", ["-std=c17", "-Wall", "-Wextra", "-c", "candidate.c", "-o", "candidate.o"]),
        "cpp" => ResolveWindowsIcx() is { } icxCpp
            ? new(icxCpp, "candidate.cpp", ["/clang:-x", "/clang:c++", "/clang:-std=c++20", "/clang:-Wall", "/clang:-Wextra", "/clang:-Werror=return-type", "/clang:-fsyntax-only", "candidate.cpp"])
            : new("c++", "candidate.cpp", ["-std=c++20", "-Wall", "-Wextra", "-c", "candidate.cpp", "-o", "candidate.o"]),
        "javascript" => new("node", "candidate.js", ["--check", "candidate.js"]),
        "typescript" => new("npx", "candidate.ts", ["--no-install", "tsc", "--pretty", "false", "--noEmit", "--target", "ES2022", "--module", "NodeNext", "--moduleResolution", "NodeNext", "candidate.ts"]),
        "rust" => new("rustc", "candidate.rs", ["--edition=2021", "--crate-type=lib", "candidate.rs", "-o", "candidate.rlib"]),
        "go" => new("go", "candidate.go", ["tool", "compile", "candidate.go"]),
        "bash" => new("bash", "candidate.sh", ["-n", "candidate.sh"]),
        "ruby" => new("ruby", "candidate.rb", ["-c", "candidate.rb"]),
        "php" => new("php", "candidate.php", ["-l", "candidate.php"]),
        "java" => JavaInvocation(source),
        "c-sharp" => new(
            "dotnet", "Candidate.cs",
            ["build", "candidate.csproj", "--no-restore", "--nologo", "--verbosity", "quiet"],
            "candidate.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework><OutputType>Library</OutputType><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable></PropertyGroup></Project>",
            ["restore", "candidate.csproj", "--ignore-failed-sources", "--nologo"]),
        "cuda" => new("nvcc", "candidate.cu", ["-std=c++17", "-c", "candidate.cu", "-o", "candidate.o"]),
        "fortran" => new("gfortran", "candidate.f90", ["-fsyntax-only", "candidate.f90"]),
        "swift" => new("swiftc", "candidate.swift", ["-parse", "candidate.swift"]),
        "zig" => new("zig", "candidate.zig", ["ast-check", "candidate.zig"]),
        "llvm" => new("llvm-as", "candidate.ll", ["candidate.ll", "-o", "candidate.bc"]),
        "ispc" => new("ispc", "candidate.ispc", ["--syntax-only", "candidate.ispc"]),
        "nasm" => new("nasm", "candidate.asm", ["-f", "elf64", "candidate.asm", "-o", "candidate.o"]),
        "asm" => new("cc", "candidate.s", ["-c", "candidate.s", "-o", "candidate.o"]),
        _ => null,
    };

    private static Invocation JavaInvocation(string source)
    {
        var match = PublicJavaType().Match(source);
        var file = match.Success ? match.Groups[1].Value + ".java" : "Candidate.java";
        return new Invocation("javac", file, ["-proc:none", "-d", "out", file]);
    }

    [GeneratedRegex(@"\bpublic\s+(?:class|interface|record|enum)\s+([A-Za-z_$][A-Za-z0-9_$]*)\b", RegexOptions.CultureInvariant)]
    private static partial Regex PublicJavaType();

    internal sealed record ProcessReceipt(
        bool ToolAvailable,
        bool TimedOut,
        int ExitCode,
        string Stdout,
        string Stderr,
        string TransportStatus = "completed",
        long ElapsedMs = 0);

    internal static async Task<ProcessReceipt> RunAsync(
        string tool, IReadOnlyList<string> arguments, string workingDirectory, CancellationToken ct,
        TimeSpan? compileTimeout = null)
    {
        ct.ThrowIfCancellationRequested();
        var sw = Stopwatch.StartNew();
        var start = new ProcessStartInfo(tool)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        start.Environment["npm_config_yes"] = "false";
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        start.Environment["DOTNET_NOLOGO"] = "1";

        Laplace.Ops.CapturedProcess process;
        try { process = Laplace.Ops.CapturedProcess.Start(start, DiagnosticLimit); }
        catch (Win32Exception ex) when (ex.NativeErrorCode is 2 or 3)
        {
            sw.Stop();
            return new ProcessReceipt(false, false, 127, "", $"Tool '{tool}' is not installed or not on PATH.",
                "tool_unavailable", sw.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            Laplace.Ops.LaplaceLogging.LogWarning(typeof(CodeToolchain), ex,
                "Tool start failed: {Tool}", tool);
            throw;
        }

        try
        {
            Laplace.Ops.CapturedProcess.Result result;
            bool timedOut = false;
            try { result = await process.Completion.WaitAsync(compileTimeout ?? CompileTimeout, ct); }
            catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
            {
                await process.TerminateAsync();
                ct.ThrowIfCancellationRequested();
                timedOut = true;
                result = await process.Completion;
            }
            sw.Stop();
            if (result.OutputIncomplete)
                throw new IOException($"Tool '{tool}' exited but its output pipes did not close within the drain deadline.");
            return new ProcessReceipt(true, timedOut, timedOut ? 124 : result.ExitCode,
                Trim(result.Stdout), Trim(result.Stderr),
                timedOut ? "timed_out" : "completed", sw.ElapsedMilliseconds);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            Laplace.Ops.LaplaceLogging.LogWarning(typeof(CodeToolchain), ex,
                "Tool execution failed: {Tool} process={ChildProcessId}", tool, process.Id);
            throw;
        }
        finally
        {
            if (process.Completion.IsCompleted) process.Dispose();
        }
    }

    private static string Trim(string value)
    {
        value = value.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
        if (value.Length <= DiagnosticLimit) return value;
        return value[..DiagnosticLimit] + "\n…[truncated]";
    }
}

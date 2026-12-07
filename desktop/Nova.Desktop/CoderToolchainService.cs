using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Win32;

namespace Nova.Desktop;

internal sealed record CoderToolchainPackage(
    string Key, string Name, string Publisher, string WingetId, string InstallNotes);

internal sealed record CoderProcessCommand(
    string FileName, IReadOnlyList<string> Arguments, string DisplayText);

internal sealed record CoderProjectTaskPlan(
    string ProjectType,
    string Task,
    string WorkingDirectory,
    IReadOnlyList<CoderProcessCommand> Commands);

internal static class CoderToolchainService
{
    private static readonly IReadOnlyDictionary<string, CoderToolchainPackage> Packages =
        new Dictionary<string, CoderToolchainPackage>(StringComparer.OrdinalIgnoreCase)
        {
            ["python"] = new(
                "python", "Python 3.13", "Python Software Foundation",
                "Python.Python.3.13", "Enthält Python und pip."),
            ["node"] = new(
                "node", "Node.js LTS", "OpenJS Foundation",
                "OpenJS.NodeJS.LTS", "Enthält Node.js und npm."),
            ["dotnet"] = new(
                "dotnet", ".NET SDK 10", "Microsoft Corporation",
                "Microsoft.DotNet.SDK.10", "Enthält das .NET 10 SDK."),
            ["git"] = new(
                "git", "Git", "The Git Development Community",
                "Git.Git", "Installiert die Git-Kommandozeilenwerkzeuge."),
            ["java"] = new(
                "java", "Eclipse Temurin JDK 21", "Eclipse Adoptium",
                "EclipseAdoptium.Temurin.21.JDK",
                "Java-Projekte mit Gradle-Wrapper laden ihre passende Gradle-Version beim Build."),
            ["cmake"] = new(
                "cmake", "CMake", "Kitware",
                "Kitware.CMake", "Installiert CMake für native Projekte."),
            ["windows_native"] = new(
                "windows_native", "Visual Studio 2022 Build Tools", "Microsoft Corporation",
                "Microsoft.VisualStudio.2022.BuildTools",
                "Im Installer „Desktopentwicklung mit C++“ sowie ein Windows SDK auswählen."),
            ["android"] = new(
                "android", "Android Studio", "Google LLC",
                "Google.AndroidStudio",
                "Android SDK und Plattformen anschließend im SDK Manager auswählen; Lizenzdialoge selbst prüfen.")
        };

    public static bool TryGetPackage(string key, out CoderToolchainPackage? package) =>
        Packages.TryGetValue(key.Trim(), out package);

    public static Task<string?> GetWingetVersionAsync(CancellationToken cancellationToken) =>
        ProbeCommandAsync("winget", ["--version"], cancellationToken);

    public static Task<string?> GetInstalledToolVersionAsync(
        string key, CancellationToken cancellationToken) =>
        key.ToLowerInvariant() switch
        {
            "python" => ProbePythonVersionAsync(cancellationToken),
            "node" => ProbeCommandAsync("node", ["--version"], cancellationToken),
            "dotnet" => ProbeCommandAsync("dotnet", ["--list-sdks"], cancellationToken),
            "git" => ProbeCommandAsync("git", ["--version"], cancellationToken),
            "java" => ProbeCommandAsync("java", ["--version"], cancellationToken),
            "cmake" => ProbeCommandAsync("cmake", ["--version"], cancellationToken),
            "windows_native" => Task.FromResult(FindMsBuildExecutable()),
            "android" => GetAndroidInstallationAsync(cancellationToken),
            _ => Task.FromResult<string?>(null)
        };

    public static async Task<string> GetEnvironmentReportAsync(CancellationToken cancellationToken)
    {
        var results = await Task.WhenAll(new[]
        {
            ProbePythonAsync(cancellationToken),
            ProbeNamedAsync("Node.js", cancellationToken, ("node", new[] { "--version" })),
            ProbeNamedAsync("npm", cancellationToken, BatchCommand("npm.cmd", "--version")),
            ProbeNamedAsync(".NET SDK", cancellationToken, ("dotnet", new[] { "--list-sdks" })),
            ProbeNamedAsync("Git", cancellationToken, ("git", new[] { "--version" })),
            ProbeNamedAsync("Java JDK", cancellationToken, ("java", new[] { "--version" })),
            ProbeNamedAsync("Gradle", cancellationToken,
                BatchCommand("gradle.bat", "--version"),
                ("gradle", new[] { "--version" })),
            ProbeNamedAsync("Maven", cancellationToken,
                BatchCommand("mvn.cmd", "--version"),
                ("mvn", new[] { "--version" })),
            ProbeNamedAsync("CMake", cancellationToken, ("cmake", new[] { "--version" })),
            ProbeNamedAsync("Android adb", cancellationToken, ("adb", new[] { "version" })),
            ProbeNamedAsync("Android sdkmanager", cancellationToken,
                BatchCommand("sdkmanager.bat", "--version"),
                ("sdkmanager", new[] { "--version" }))
        });
        var lines = results.Select(result =>
            $"{(result.Item2 is null ? "Nicht gefunden" : "Gefunden")}: {result.Item1}" +
            (result.Item2 is null ? "" : $" — {result.Item2}")).ToList();
        var msBuildPath = FindMsBuildExecutable();
        lines.Add(msBuildPath is null
            ? "Nicht gefunden: MSBuild / Visual Studio Build Tools"
            : $"Gefunden: MSBuild — {msBuildPath}");
        var windowsSdk = FindWindowsSdkPath();
        lines.Add(windowsSdk is null
            ? "Nicht gefunden: Windows SDK"
            : $"Gefunden: Windows SDK — {windowsSdk}");

        var androidSdk = FindAndroidSdkRoot();
        lines.Add(androidSdk is null
            ? "Nicht gefunden: Android SDK (ANDROID_SDK_ROOT, ANDROID_HOME oder Standardpfad)"
            : $"Android SDK-Pfad: {androidSdk}");

        lines.Add("");
        lines.Add("Verfügbare, einzeln freigabepflichtige Installationen:");
        lines.AddRange(Packages.Values.OrderBy(package => package.Name)
            .Select(package => $"- {package.Key}: {package.Name} ({package.WingetId})"));
        lines.Add("NOVA hat keine Installationen oder Builds gestartet.");
        return string.Join(Environment.NewLine, lines);
    }

    public static async Task<string> InstallPackageAsync(
        CoderToolchainPackage package, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "winget",
                Arguments = $"install --exact --id {package.WingetId} --source winget --interactive",
                UseShellExecute = true,
                CreateNoWindow = false
            }
        };

        if (!process.Start())
            throw new InvalidOperationException("winget konnte nicht gestartet werden.");
        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return "Der Installationsprozess läuft möglicherweise weiter; NOVA hat ihn nicht beendet. " +
                   "Starte NOVA nach der Installation neu, damit neue PATH-Einträge übernommen werden.";
        }

        return process.ExitCode == 0
            ? $"winget meldet eine erfolgreiche Installation von {package.Name}. " +
              "Starte NOVA neu, damit neue PATH-Einträge übernommen werden."
            : $"winget wurde mit Exitcode {process.ExitCode} beendet. " +
              "Prüfe das angezeigte Installerfenster; NOVA hat keine Lizenz- oder UAC-Abfrage bestätigt.";
    }

    public static CoderProjectTaskPlan CreateTaskPlan(
        string projectDirectory, string projectType, string task)
    {
        projectType = projectType.Trim().ToLowerInvariant();
        task = task.Trim().ToLowerInvariant();
        if (task is not ("build" or "test" or "check"))
            throw new InvalidDataException("task muss build, test oder check sein.");

        if (projectType == "auto")
        {
            var detected = DetectProjectTypes(projectDirectory);
            if (detected.Count == 0)
                throw new InvalidDataException(
                    "Kein unterstützter Projektmarker gefunden. Wähle den Unterordner mit package.json, " +
                    "pyproject.toml, einer .csproj/.sln-, Gradle-, Maven- oder CMake-Datei.");
            if (detected.Count > 1)
                throw new InvalidDataException(
                    "Mehrere Projektarten gefunden: " + string.Join(", ", detected) +
                    ". Gib project_type ausdrücklich an.");
            projectType = detected[0];
        }

        return projectType switch
        {
            "python" => CreatePythonPlan(projectDirectory, task),
            "web" => CreateWebPlan(projectDirectory, task),
            "dotnet" => CreateDotnetPlan(projectDirectory, task),
            "java" => CreateJavaPlan(projectDirectory, task, android: false),
            "android" => CreateJavaPlan(projectDirectory, task, android: true),
            "windows_native" => CreateNativePlan(projectDirectory, task),
            _ => throw new InvalidDataException(
                "project_type muss auto, python, web, dotnet, java, android oder windows_native sein.")
        };
    }

    public static async Task<string> RunProjectTaskAsync(
        CoderProjectTaskPlan plan, CancellationToken cancellationToken)
    {
        var results = new List<string>();
        foreach (var command in plan.Commands)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = await RunBuildCommandAsync(
                command, plan.WorkingDirectory, cancellationToken);
            results.Add(result);
            if (!result.StartsWith("Exitcode 0", StringComparison.Ordinal))
                break;
        }

        return $"{plan.ProjectType} {plan.Task} abgeschlossen:\n" +
               string.Join(Environment.NewLine + Environment.NewLine, results);
    }

    private static async Task<(string Name, string? Version)> ProbeNamedAsync(
        string name,
        CancellationToken cancellationToken,
        params (string FileName, IReadOnlyList<string> Arguments)[] commands)
    {
        var version = await ProbeNamedVersionAsync(cancellationToken, commands);
        return (name, version);
    }

    private static async Task<(string Name, string? Version)> ProbePythonAsync(
        CancellationToken cancellationToken) =>
        ("Python", await ProbePythonVersionAsync(cancellationToken));

    private static async Task<string?> ProbePythonVersionAsync(
        CancellationToken cancellationToken)
    {
        var python = FindOnPath("python.exe");
        if (python is not null)
            return await ProbeCommandAsync(python, ["--version"], cancellationToken);

        var launcher = FindOnPath("py.exe");
        return launcher is null
            ? null
            : await ProbeCommandAsync(launcher, ["-3", "--version"], cancellationToken);
    }

    private static async Task<string?> ProbeNamedVersionAsync(
        CancellationToken cancellationToken,
        params (string FileName, IReadOnlyList<string> Arguments)[] commands)
    {
        foreach (var command in commands)
        {
            var version = await ProbeCommandAsync(
                command.FileName, command.Arguments, cancellationToken);
            if (version is not null)
                return version;
        }

        return null;
    }

    private static async Task<string?> GetAndroidInstallationAsync(
        CancellationToken cancellationToken)
    {
        var sdkRoot = FindAndroidSdkRoot();
        if (sdkRoot is not null)
            return sdkRoot;

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var studioPaths = new[]
        {
            Path.Combine(localAppData, "Programs", "Android Studio", "bin", "studio64.exe"),
            Path.Combine(programFiles, "Android", "Android Studio", "bin", "studio64.exe")
        };
        var studioPath = studioPaths.FirstOrDefault(File.Exists);

        var adbVersion = await ProbeCommandAsync("adb", ["version"], cancellationToken);
        if (adbVersion is not null)
            return adbVersion;
        return studioPath is null
            ? null
            : $"Android Studio installiert, SDK nicht gefunden; SDK-Manager: {studioPath}";
    }

    private static string? FindAndroidSdkRoot()
    {
        var configuredRoot = Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT")
                             ?? Environment.GetEnvironmentVariable("ANDROID_HOME");
        if (!string.IsNullOrWhiteSpace(configuredRoot) && Directory.Exists(configuredRoot))
            return configuredRoot;

        var defaultRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Android", "Sdk");
        return Directory.Exists(defaultRoot) ? defaultRoot : null;
    }

    private static async Task<string?> ProbeCommandAsync(
        string executable,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken)
    {
        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = executable,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                }
            };
            foreach (var argument in arguments)
                process.StartInfo.ArgumentList.Add(argument);
            if (!process.Start())
                return null;

            var outputTask = process.StandardOutput.ReadToEndAsync();
            var errorTask = process.StandardError.ReadToEndAsync();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(4));
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
                return null;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
                throw;
            }
            var output = string.Join(" ", new[] { await outputTask, await errorTask }
                .Select(value => value.Trim())
                .Where(value => value.Length > 0));
            if (process.ExitCode != 0 || output.Length == 0)
                return null;
            return output.Length > 180 ? output[..180] + "…" : output;
        }
        catch (Win32Exception error) when (error.NativeErrorCode == 2)
        {
            return null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
    }

    private static List<string> DetectProjectTypes(string directory)
    {
        var detected = new List<string>();
        var hasGradleSettings = FileExists(directory, "settings.gradle")
                                || FileExists(directory, "settings.gradle.kts");
        var hasAndroid = hasGradleSettings
                         && (FileExists(directory, "AndroidManifest.xml")
                             || FileExists(Path.Combine(directory, "app", "src", "main"),
                                 "AndroidManifest.xml"));
        if (hasAndroid)
            detected.Add("android");

        if (FileExists(directory, "package.json"))
            detected.Add("web");
        if (HasAnyFile(directory, "*.csproj") || HasAnyFile(directory, "*.slnx")
            || HasAnyFile(directory, "*.sln"))
            detected.Add("dotnet");
        if (HasAnyFile(directory, "*.py") || FileExists(directory, "pyproject.toml")
            || FileExists(directory, "requirements.txt") || FileExists(directory, "setup.py"))
            detected.Add("python");
        if (!hasAndroid
            && (FileExists(directory, "pom.xml")
                || FileExists(directory, "build.gradle")
                || FileExists(directory, "build.gradle.kts")))
            detected.Add("java");
        if (FileExists(directory, "CMakeLists.txt") || HasAnyFile(directory, "*.vcxproj")
            || SolutionContainsProject(directory, ".vcxproj"))
            detected.Add("windows_native");
        return detected;
    }

    private static CoderProjectTaskPlan CreatePythonPlan(string directory, string task)
    {
        if (!HasAnyFile(directory, "*.py") && !FileExists(directory, "pyproject.toml")
            && !FileExists(directory, "requirements.txt") && !FileExists(directory, "setup.py"))
            throw new InvalidDataException("In diesem Ordner wurde kein Python-Projekt gefunden.");

        var pythonPrefix = ResolvePythonPrefix();
        var localPython = Path.Combine(directory, ".venv", "Scripts", "python.exe");
        var useLocalPython = File.Exists(localPython);
        var prefix = useLocalPython ? new[] { localPython } : pythonPrefix;
        var commands = new List<CoderProcessCommand>();

        if (File.Exists(Path.Combine(directory, "requirements.txt")) && !useLocalPython)
        {
            commands.Add(PythonProcess(pythonPrefix, ["-m", "venv", ".venv"]));
            prefix = [localPython];
            commands.Add(PythonProcess(prefix, [
                "-m", "pip", "install", "-r", "requirements.txt"
            ]));
        }

        string[] arguments = task switch
        {
            "check" => [.. prefix, "-m", "compileall", "-q", "."],
            "test" when FileExists(directory, "pytest.ini")
                         || FileExists(directory, "conftest.py") =>
                [.. prefix, "-m", "pytest", "-q"],
            "test" => [.. prefix, "-m", "unittest", "discover", "-v"],
            "build" when FileExists(directory, "pyproject.toml")
                         || FileExists(directory, "setup.py") =>
                [.. prefix, "-m", "pip", "wheel", "--no-deps", "--wheel-dir", "dist", "."],
            "build" => throw new InvalidDataException(
                "Für ein Python-Paket-Build werden pyproject.toml oder setup.py benötigt."),
            _ => throw new InvalidDataException("Unbekannte Python-Aufgabe.")
        };
        var display = string.Join(" ", arguments);
        commands.Add(new CoderProcessCommand(prefix[0], arguments.Skip(1).ToArray(), display));
        return Plan("Python", task, directory, commands.ToArray());
    }

    private static CoderProjectTaskPlan CreateWebPlan(string directory, string task)
    {
        var packagePath = Path.Combine(directory, "package.json");
        if (!File.Exists(packagePath))
            throw new InvalidDataException("In diesem Ordner wurde keine package.json gefunden.");

        JsonDocument package;
        try
        {
            package = JsonDocument.Parse(File.ReadAllText(packagePath));
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("package.json enthält ungültiges JSON.", error);
        }
        using (package)
        {
        var script = task switch
        {
            "build" => "build",
            "test" => "test",
            "check" => HasNpmScript(package.RootElement, "typecheck") ? "typecheck" : "lint",
            _ => throw new InvalidDataException("Unbekannte Web-Aufgabe.")
        };
        if (!HasNpmScript(package.RootElement, script))
            throw new InvalidDataException(
                $"package.json enthält kein npm-Script „{script}“. NOVA hat nichts ausgeführt.");

        var commands = new List<CoderProcessCommand>();
        if (!Directory.Exists(Path.Combine(directory, "node_modules")))
        {
            var lockFileExists = FileExists(directory, "package-lock.json")
                                 || FileExists(directory, "npm-shrinkwrap.json");
            var installCommand = BatchCommand(
                "npm.cmd", lockFileExists ? "ci" : "install");
            commands.Add(new CoderProcessCommand(
                installCommand.FileName,
                installCommand.Arguments,
                lockFileExists ? "npm ci" : "npm install"));
        }
        var (fileName, arguments) = BatchCommand("npm.cmd", "run " + script);
        commands.Add(new CoderProcessCommand(fileName, arguments, $"npm run {script}"));
        return Plan("Web/Node.js", task, directory, commands.ToArray());
        }
    }

    private static CoderProjectTaskPlan CreateDotnetPlan(string directory, string task)
    {
        var projects = FindProjectFiles(directory, "*.csproj");
        var solutions = FindProjectFiles(directory, "*.sln")
            .Concat(FindProjectFiles(directory, "*.slnx"))
            .ToArray();
        var project = projects.Length == 1
            ? projects[0]
            : solutions.Length == 1
                ? solutions[0]
                : throw new InvalidDataException(
                    projects.Length == 0 && solutions.Length == 0
                        ? "In diesem Ordner wurde kein .NET-Projekt gefunden."
                        : "Mehrere .NET-Projekte oder Lösungen gefunden. Wähle einen Projekt-Unterordner mit genau einem Ziel.");
        var arguments = task switch
        {
            "build" => new[] { "build", project, "--nologo" },
            "test" => new[] { "test", project, "--nologo" },
            "check" => new[] { "build", project, "--nologo" },
            _ => throw new InvalidDataException("Unbekannte .NET-Aufgabe.")
        };
        return Plan(".NET", task, directory,
            new CoderProcessCommand("dotnet", arguments, "dotnet " + string.Join(" ", arguments)));
    }

    private static CoderProjectTaskPlan CreateJavaPlan(
        string directory, string task, bool android)
    {
        var gradle = FileExists(directory, "build.gradle")
                     || FileExists(directory, "build.gradle.kts")
                     || FileExists(directory, "settings.gradle")
                     || FileExists(directory, "settings.gradle.kts");
        var maven = FileExists(directory, "pom.xml");
        if (!gradle && !maven)
            throw new InvalidDataException("In diesem Ordner wurde kein Gradle- oder Maven-Projekt gefunden.");

        if (gradle)
        {
            var wrapper = File.Exists(Path.Combine(directory, "gradlew.bat"));
            var command = android
                ? task switch
                {
                    "build" => "assembleDebug",
                    "test" => "testDebugUnitTest",
                    "check" => "check",
                    _ => throw new InvalidDataException("Unbekannte Android-Aufgabe.")
                }
                : task switch
                {
                    "build" => "build",
                    "test" => "test",
                    "check" => "check",
                    _ => throw new InvalidDataException("Unbekannte Java-Aufgabe.")
                };
            var process = wrapper
                ? BatchCommand("gradlew.bat", command)
                : BatchCommand("gradle.bat", command);
            return Plan(android ? "Android/Gradle" : "Java/Gradle", task, directory,
                new CoderProcessCommand(process.FileName, process.Arguments,
                    $"{(wrapper ? "gradlew.bat" : "gradle")} {command}"));
        }

        var mavenCommand = task switch
        {
            "build" or "check" => "verify",
            "test" => "test",
            _ => throw new InvalidDataException("Unbekannte Maven-Aufgabe.")
        };
        var mavenWrapper = File.Exists(Path.Combine(directory, "mvnw.cmd"));
        var mavenProcess = BatchCommand(
            mavenWrapper ? "mvnw.cmd" : "mvn.cmd", mavenCommand);
        return Plan("Java/Maven", task, directory,
            new CoderProcessCommand(mavenProcess.FileName, mavenProcess.Arguments,
                $"{(mavenWrapper ? "mvnw.cmd" : "mvn")} {mavenCommand}"));
    }

    private static CoderProjectTaskPlan CreateNativePlan(string directory, string task)
    {
        var cmake = FileExists(directory, "CMakeLists.txt");
        if (cmake)
        {
            if (task == "check")
                return Plan("Windows/CMake", task, directory,
                    new CoderProcessCommand("cmake", ["-S", ".", "-B", ".nova-build"],
                        "cmake -S . -B .nova-build"));

            var commands = new List<CoderProcessCommand>
            {
                new("cmake", ["-S", ".", "-B", ".nova-build"],
                    "cmake -S . -B .nova-build"),
                new("cmake", ["--build", ".nova-build", "--config", "Release"],
                    "cmake --build .nova-build --config Release")
            };
            if (task == "test")
                commands.Add(new CoderProcessCommand(
                    "ctest", ["--test-dir", ".nova-build", "--output-on-failure"],
                    "ctest --test-dir .nova-build --output-on-failure"));
            return Plan("Windows/CMake", task, directory, commands.ToArray());
        }

        var project = FindSingleProjectFile(directory, "*.vcxproj")
                      ?? FindSingleProjectFile(directory, "*.sln")
                      ?? throw new InvalidDataException(
                          "Für native Windows-Projekte benötigt NOVA CMakeLists.txt, .vcxproj oder eine Visual-Studio-Lösung.");
        if (task == "test")
            throw new InvalidDataException("Für .vcxproj-Projekte ist kein einheitlicher Testbefehl verfügbar.");
        var msBuild = FindMsBuildExecutable() ?? "msbuild";
        return Plan("Windows/MSBuild", task, directory,
            new CoderProcessCommand(msBuild,
                [project, "/m", "/t:Build", "/p:Configuration=Release"],
                $"{msBuild} {project} /m /t:Build /p:Configuration=Release"));
    }

    private static string[] ResolvePythonPrefix()
    {
        if (FindOnPath("python.exe") is not null)
            return ["python"];
        if (FindOnPath("py.exe") is not null)
            return ["py", "-3"];
        return ["python"];
    }

    private static CoderProcessCommand PythonProcess(
        IReadOnlyList<string> prefix, IReadOnlyList<string> arguments)
    {
        var allArguments = prefix.Skip(1).Concat(arguments).ToArray();
        return new CoderProcessCommand(
            prefix[0], allArguments, string.Join(" ", prefix.Concat(arguments)));
    }

    private static string? FindMsBuildExecutable()
    {
        var inPath = FindOnPath("MSBuild.exe");
        if (inPath is not null)
            return inPath;

        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        if (string.IsNullOrWhiteSpace(programFilesX86))
            return null;

        foreach (var version in new[] { "2022", "2019" })
        foreach (var edition in new[] { "BuildTools", "Community", "Professional", "Enterprise" })
        {
            var path = Path.Combine(programFilesX86, "Microsoft Visual Studio", version,
                edition, "MSBuild", "Current", "Bin", "MSBuild.exe");
            if (File.Exists(path))
                return path;
        }

        return null;
    }

    public static string? FindWindowsSdkPath()
    {
        var root = Environment.GetEnvironmentVariable("WindowsSdkDir");
        if (string.IsNullOrWhiteSpace(root))
        {
            try
            {
                root = Registry.GetValue(
                    @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows Kits\Installed Roots",
                    "KitsRoot10",
                    null) as string;
            }
            catch (System.Security.SecurityException)
            {
                return null;
            }
        }

        var includeDirectory = string.IsNullOrWhiteSpace(root)
            ? null
            : Path.Combine(root, "Include");
        if (includeDirectory is null || !Directory.Exists(includeDirectory))
            return null;

        return Directory.EnumerateDirectories(includeDirectory)
            .OrderByDescending(path => path, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(path => File.Exists(Path.Combine(path, "um", "Windows.h")));
    }

    private static bool SolutionContainsProject(string directory, string projectExtension)
    {
        foreach (var solution in Directory.EnumerateFiles(directory, "*.sln", SearchOption.TopDirectoryOnly))
        {
            if ((File.GetAttributes(solution) & FileAttributes.ReparsePoint) != 0)
                continue;
            if (File.ReadLines(solution)
                .Take(10_000)
                .Any(line => line.Contains(projectExtension, StringComparison.OrdinalIgnoreCase)))
                return true;
        }
        return false;
    }

    private static string? FindOnPath(string fileName)
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(directory.Trim('"'), fileName);
            if (!File.Exists(candidate))
                continue;
            if (candidate.Contains(
                    $"{Path.DirectorySeparatorChar}Microsoft{Path.DirectorySeparatorChar}WindowsApps{Path.DirectorySeparatorChar}",
                    StringComparison.OrdinalIgnoreCase))
                continue;
            return candidate;
        }
        return null;
    }

    private static CoderProjectTaskPlan Plan(
        string type, string task, string directory, params CoderProcessCommand[] commands) =>
        new(type, task, directory, commands);

    private static bool HasNpmScript(JsonElement package, string scriptName) =>
        package.TryGetProperty("scripts", out var scripts)
        && scripts.ValueKind == JsonValueKind.Object
        && scripts.TryGetProperty(scriptName, out var script)
        && script.ValueKind == JsonValueKind.String
        && !string.IsNullOrWhiteSpace(script.GetString());

    private static string? FindSingleProjectFile(string directory, string pattern)
    {
        var files = FindProjectFiles(directory, pattern);
        if (files.Length > 1)
            throw new InvalidDataException(
                $"Mehrere Dateien vom Typ {pattern} gefunden. Wähle einen Projekt-Unterordner mit genau einem Projekt.");
        return files.SingleOrDefault();
    }

    private static string[] FindProjectFiles(string directory, string pattern) =>
        Directory.EnumerateFiles(directory, pattern, SearchOption.TopDirectoryOnly)
            .Where(path => (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private static bool HasAnyFile(string directory, string pattern) =>
        Directory.EnumerateFiles(directory, pattern, SearchOption.TopDirectoryOnly)
            .Any(path => (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0);

    private static bool FileExists(string directory, string fileName)
    {
        var path = Path.Combine(directory, fileName);
        return File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0;
    }

    private static (string FileName, IReadOnlyList<string> Arguments) BatchCommand(
        string command, string argument)
    {
        var comSpec = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe";
        return (comSpec, ["/d", "/c", command + " " + argument]);
    }

    private static async Task<string> RunBuildCommandAsync(
        CoderProcessCommand command,
        string workingDirectory,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = command.FileName,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var argument in command.Arguments)
            startInfo.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
            throw new InvalidOperationException($"Befehl konnte nicht gestartet werden: {command.DisplayText}");
        var outputTask = process.StandardOutput.ReadToEndAsync();
        var errorTask = process.StandardError.ReadToEndAsync();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            if (cancellationToken.IsCancellationRequested)
                throw;
            return $"Zeitlimit überschritten: {command.DisplayText}";
        }

        var output = (await outputTask) + Environment.NewLine + (await errorTask);
        if (output.Length > 12_000)
            output = output[^12_000..];
        if (process.ExitCode == 0
            && command.DisplayText.Contains("unittest discover", StringComparison.Ordinal)
            && output.Contains("Ran 0 tests", StringComparison.Ordinal))
            return "Keine Python-Tests gefunden; Exitcode 0 ist kein Nachweis für getestete Fälle.\n" +
                   output.Trim();
        if (process.ExitCode == 0
            && command.DisplayText.StartsWith("ctest ", StringComparison.Ordinal)
            && output.Contains("No tests were found", StringComparison.OrdinalIgnoreCase))
            return "Keine CTest-Fälle gefunden; Exitcode 0 ist kein Nachweis für getestete Fälle.\n" +
                   output.Trim();
        return $"Exitcode {process.ExitCode}: {command.DisplayText}\n{output.Trim()}";
    }
}

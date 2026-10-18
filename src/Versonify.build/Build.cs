using System;
using System.IO;
using System.Linq;
using Fallout.Common;
using Fallout.Common.CI.AzurePipelines;
using Fallout.Common.Git;
using Fallout.Common.IO;
using Fallout.Common.Tooling;
using Fallout.Common.Tools.PowerShell;
using Fallout.Solutions;
using Plisky.Diagnostics;
using Plisky.Diagnostics.Listeners;
using Serilog;

[AzurePipelines(AzurePipelinesImage.UbuntuLatest, AutoGenerate = false, InvokedTargets = new[] {
    nameof(ArrangeStep), nameof(ConstructStep), nameof(ExamineStep), nameof(PackageStep), nameof(ReleaseStep)
})]
public partial class Build : FalloutBuild {
    private readonly AbsolutePath? ArtifactsDirectory;

    private readonly AzurePipelinesBuildReason? BuildReason =
        Enum.TryParse<AzurePipelinesBuildReason>(Environment.GetEnvironmentVariable("BUILD_REASON"), true, out var result)
            ? result
            : null;

    [Parameter("Configuration to build - Default is 'Debug' (local) or 'Release' (server)")]
    private readonly Configuration Configuration = IsLocalBuild ? Configuration.Debug : Configuration.Release;

    [GitRepository] private readonly GitRepository? GitRepository;

    [Parameter("Increment the major version digit instead of patch.")]
    private readonly bool IsMajor = false;

    [Parameter("Increment the minor version digit instead of patch.")]
    private readonly bool IsMinor = false;

    [Parameter("PreRelease will only release a pre-release version of the package.  Uses pre-release versioning.")]
    private readonly bool PreRelease = true;

    [Parameter("Specifies a quick version command for the versioning quick step", Name = "QuickVersion")]
    private readonly string QuickVersion = "";

    [Parameter("Set the release name in the pre-release version store.")]
    private readonly string? ReleaseName;

    [Parameter("Uses a simpler logging approach that adds stability if required.", Name = "SimplifyLogging")]
    private readonly bool SingleThreadedTrace = false;

    [Solution] private readonly Solution? Solution;

    // Optional inbound parameter from pipeline / command line. If specified it overrides automatic mapping.
    [Parameter("AnalysisMode override parameter", Name = "AnalysisMode")]
    private readonly string? analysisModeOverride;

    [Parameter("Specifies the build type (CI, Release, Nightly) - Default is 'CI'", Name = "BuildType")]
    private readonly string buildType = "CI";

    [Parameter("Full version number")] private string FullVersionNumber = string.Empty;

    private AnalysisMode analysisMode;
    public Bilge b = new("Nuke", tl: System.Diagnostics.SourceLevels.Verbose);

    protected LocalBuildReporting? reporting;

    protected LocalBuildConfig? settings;

    public Target Initialise => _ => _
        .Before(ExamineStep, Wrapup)
        .Triggers(Wrapup)
        .Executes(() => {
            if (Solution == null) {
                Log.Error("Build>Initialise>Solution is null.");
                throw new InvalidOperationException("The solution must be set");
            }

            if (SingleThreadedTrace) {
                // This is to work around a bug where trace was not being written.
                Bilge.SimplifyRouter();
            }

            var hnd = new TCPHandler("127.0.0.1", 9060, true);
            hnd.SetFormatter(new FlimFlamV4Formatter());
            Bilge.AddHandler(hnd);

            Bilge.SetConfigurationResolver((a, b) => { return System.Diagnostics.SourceLevels.Verbose; });

            b = new Bilge("Nuke", tl: System.Diagnostics.SourceLevels.Verbose);

            Bilge.Alert.Online("Versonify-Build");
            b.Info.Log("Versonify Build Process Initialised, preparing Initialisation section.");

            string versioningFileBase = @"%NEXUSCONFIG%[R::plisky[L::https://pliskynexus.yellowwater-365987e0.uksouth.azurecontainerapps.io/repository/plisky/vstore/";
            string versioningFilePre = "versonify-pre.vstore";
            string versioningFileRelease = "versonify.vstore";

#if false
               // Debugging vstores used to debug versioning issues without messing with the main sequence.
               versioningFilePre = "versonify-version-pre.store";
               versioningFileRelease = "versonify-version.store";
#endif

            if (!Enum.TryParse<BuildType>(buildType, true, out var parsedBuildType) || !Enum.IsDefined(parsedBuildType)) {
                parsedBuildType = BuildType.Unknown;
            }

            settings = new LocalBuildConfig {
                NonDestructive = false,
                MainProjectName = "Versonify",
                MollyPrimaryToken = "%NEXUSCONFIG%[R::plisky[L::https://pliskynexus.yellowwater-365987e0.uksouth.azurecontainerapps.io/repository/plisky/primaryfiles/XXVERSIONNAMEXX/",
                MollyRulesToken = "%NEXUSCONFIG%[R::plisky[L::https://pliskynexus.yellowwater-365987e0.uksouth.azurecontainerapps.io/repository/plisky/molly/XXVERSIONNAMEXX/defaultrules.mollyset",
                MollyRulesVersion = "latest",
                VersioningPersistanceToken = versioningFileBase + versioningFilePre,
                VersioningPersistanceTokenRelease = versioningFileBase + versioningFileRelease,
                ArtifactsDirectory = Path.Combine(Path.GetTempPath(), "_build\\vsfbld\\"),
                DependenciesDirectory = Solution.Projects.First(x => x.Name == "_Dependencies").Directory,
                ActiveVersionNumber = "Not Set",
                BuildType = parsedBuildType
            };

            reporting = new LocalBuildReporting();

            if (settings.NonDestructive) {
                Log.Information("Build > Initialise > Finish - In Non Destructive Mode.");
            } else {
                Log.Information("Build>Initialise> Finish - In Destructive Mode.");
            }
        });

    public Target NexusLive => _ => _
        .After(Initialise)
        .DependsOn(Initialise)
        .Executes(() => {
            string? dotb = Environment.GetEnvironmentVariable("DOTB_BUILDTOOLS");
            if (!string.IsNullOrWhiteSpace(dotb)) {
                Log.Information($"Build> Ensure Nexus Is Live>  Build Tools Directory: {dotb}");

                string nexusInitScript = Path.Combine(dotb, "scripts", "nexusInit.ps1");
                if (File.Exists(nexusInitScript)) {
                    PowerShellTasks.PowerShell(x =>
                        x.SetFile(nexusInitScript)
                            .SetFileArguments("checkup")
                            .SetProcessToolPath("pwsh")
                    );
                } else {
                    Log.Error($"Build>Initialise>  Build Tools Directory: {nexusInitScript} - Nexus Init Script not found.");
                }
            } else {
                Log.Information("Build>Initialise>  Build Tools Directory: Not Set, no additional initialisation taking place.");
            }
        });

    public Target Wrapup => _ => _
        .DependsOn(Initialise)
        .After(Initialise)
        .Executes(() => {
            string verNo = settings?.ActiveVersionNumber ?? "No Version.";
            b.Info.Log("Build >> Wrapup >> All Done.");
            Log.Information($"Build>Wrapup>  Finish - Build Process Completed. [{verNo}]");
            b.Flush().Wait();
            System.Threading.Thread.Sleep(10);
        });

    public static int Main() => Execute<Build>(x => x.Compile);

    protected override void OnBuildFinished() {
        Console.WriteLine("Fin.");
        if (reporting != null && (InvokedTargets.Any(t => t.Name == nameof(MutationAnalysis)))) {
            Console.WriteLine("Mutey Lootey > " + reporting.MutationScore);
        }
    }
}
using Fallout.Common.IO;

public class LocalBuildConfig {
    public required string ActiveVersionNumber { get; set; } = "Not Set";
    public required AbsolutePath ArtifactsDirectory { get; set; }
    public required BuildType BuildType { get; set; } = BuildType.CI;
    public required AbsolutePath DependenciesDirectory { get; set; }
    public required string MainProjectName { get; set; }
    public required string MollyPrimaryToken { get; set; }
    public required string MollyRulesToken { get; set; }
    public required string MollyRulesVersion { get; set; }
    public required bool NonDestructive { get; set; } = true;
    public required string VersioningPersistanceToken { get; set; }
    public required string VersioningPersistanceTokenRelease { get; set; }
}
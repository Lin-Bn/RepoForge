using System.Text.Json.Serialization;

namespace RepoForge.Models.Pipeline;

[JsonDerivedType(typeof(MSBuildNodeConfig), "MSBuild")]
[JsonDerivedType(typeof(GitNodeConfig), "Git")]
[JsonDerivedType(typeof(GitCommitNodeConfig), "GitCommit")]
[JsonDerivedType(typeof(GitTagNodeConfig), "GitTag")]
[JsonDerivedType(typeof(GitPushNodeConfig), "GitPush")]
[JsonDerivedType(typeof(ScriptNodeConfig), "Script")]
[JsonDerivedType(typeof(VersionSaveNodeConfig), "VersionSave")]
[JsonDerivedType(typeof(VersionReadNodeConfig), "VersionRead")]
[JsonDerivedType(typeof(VersionBumpNodeConfig), "VersionBump")]
public abstract class NodeConfig
{
    public string NodeTypeId { get; init; } = string.Empty;
    public abstract ValidationResult Validate();
    public abstract NodeConfig Clone();
}

namespace DogSC.Core.Project;

/// <summary>
/// 工程文件版本契约，与 macOS 版 ProjectSchema 保持一致，确保工程双向可用。
/// 版本 23 起为紧凑工程结构；版本 24 增加画布比例；版本 27 持久化录制标记。
/// </summary>
public static class ProjectSchema
{
    public const int MinimumSupportedVersion = 23;

    public const int CurrentVersion = 27;

    public static void ValidateForDecoding(int version)
    {
        if (version < MinimumSupportedVersion)
        {
            throw new ProjectSchemaException(
                ProjectSchemaErrorKind.UnsupportedLegacyVersion,
                $"项目版本 {version} 过旧；当前应用最低支持版本 {MinimumSupportedVersion}。");
        }

        if (version > CurrentVersion)
        {
            throw new ProjectSchemaException(
                ProjectSchemaErrorKind.UnsupportedFutureVersion,
                $"项目版本 {version} 来自更新的应用；当前应用只支持到版本 {CurrentVersion}，为避免损坏项目已停止打开。");
        }
    }

    public static void ValidateForEncoding(int version)
    {
        if (version < MinimumSupportedVersion)
        {
            throw new ProjectSchemaException(
                ProjectSchemaErrorKind.RefusingToEncodeUnsupportedVersion,
                $"拒绝写入项目版本 {version}；可写入版本范围为 {MinimumSupportedVersion}...{CurrentVersion}。");
        }

        if (version > CurrentVersion)
        {
            throw new ProjectSchemaException(
                ProjectSchemaErrorKind.RefusingToEncodeFutureVersion,
                $"拒绝用当前应用覆盖未来项目版本 {version}；当前应用只支持到版本 {CurrentVersion}。");
        }
    }
}

public enum ProjectSchemaErrorKind
{
    UnsupportedLegacyVersion,
    UnsupportedFutureVersion,
    RefusingToEncodeUnsupportedVersion,
    RefusingToEncodeFutureVersion,
}

public sealed class ProjectSchemaException : Exception
{
    public ProjectSchemaException(ProjectSchemaErrorKind kind, string message)
        : base(message)
    {
        Kind = kind;
    }

    public ProjectSchemaErrorKind Kind { get; }
}

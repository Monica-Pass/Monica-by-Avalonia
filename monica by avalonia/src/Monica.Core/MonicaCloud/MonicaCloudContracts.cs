using System.Text.Json;

namespace Monica.Core.MonicaCloud;

public sealed record MonicaCloudServerConfig(
    string Name,
    string Version,
    int ProtocolVersion,
    string Domain,
    bool Initialized,
    bool SignupsAllowed,
    bool SendsAllowed,
    int Kdf,
    int KdfIterations,
    long AttachmentMaxBytes,
    bool EmailEnabled,
    bool EmailVerificationRequired,
    IReadOnlyList<string> Features);

public sealed record MonicaCloudPreloginRequest(string Email);

public sealed record MonicaCloudKdfResponse(
    int Kdf,
    int KdfIterations,
    int? KdfMemoryKib = null,
    int? KdfParallelism = null)
{
    public MonicaCloudKdfParameters ToParameters() =>
        MonicaCloudKdfPolicy.Validate(new MonicaCloudKdfParameters(
            (MonicaCloudKdfType)Kdf,
            KdfIterations,
            KdfMemoryKib,
            KdfParallelism));
}

public sealed record MonicaCloudRegisterRequest(
    string Email,
    string Name,
    string AuthHash,
    int Kdf,
    int KdfIterations,
    int? KdfMemoryKib,
    int? KdfParallelism,
    string ProtectedUserKey);

public sealed record MonicaCloudRegisterResponse(
    string Id,
    string Email,
    string Role,
    bool EmailVerificationRequired);

public sealed record MonicaCloudDeviceInfo(
    string Identifier,
    string Name,
    string Type,
    string? AppVersion = null);

public sealed record MonicaCloudPasswordTokenRequest(
    string GrantType,
    string Email,
    string AuthHash,
    MonicaCloudDeviceInfo Device,
    string? TwoFactorToken = null);

public sealed record MonicaCloudRefreshTokenRequest(
    string GrantType,
    string RefreshToken);

public sealed record MonicaCloudAccountSummary(
    string Id,
    string Email,
    string Name,
    string Role);

public sealed record MonicaCloudTokenResponse(
    string AccessToken,
    long ExpiresIn,
    string TokenType,
    string RefreshToken,
    string ProtectedUserKey,
    int Kdf,
    int KdfIterations,
    int? KdfMemoryKib,
    int? KdfParallelism,
    MonicaCloudAccountSummary Account,
    string DeviceId);

public sealed record MonicaCloudProfile(
    string Id,
    string Email,
    string Name,
    string Role,
    bool EmailVerified,
    bool TwoFactorEnabled,
    int Kdf,
    int KdfIterations,
    int? KdfMemoryKib,
    int? KdfParallelism,
    string CreationDate,
    string RevisionDate,
    string? LastLoginDate);

public sealed record MonicaCloudRevisionDateResponse(string RevisionDate);

public sealed record MonicaCloudFolderRecord(
    string Id,
    string Name,
    string CreationDate,
    string RevisionDate);

public sealed record MonicaCloudFolderWriteRequest(string Name);

public sealed record MonicaCloudAttachmentRecord(
    string Id,
    string FileName,
    string Key,
    long Size,
    string CreationDate);

public sealed record MonicaCloudAttachmentRegisterRequest(
    string FileName,
    string Key,
    long Size);

public sealed record MonicaCloudAttachmentRegisterResponse(
    string Id,
    string UploadUrl,
    MonicaCloudAttachmentRecord Attachment);

public sealed record MonicaCloudItemRecord(
    string Id,
    int Type,
    string? FolderId,
    bool Favorite,
    string Key,
    string Data,
    IReadOnlyList<MonicaCloudAttachmentRecord> Attachments,
    string CreationDate,
    string RevisionDate,
    string? DeletedDate,
    string? ArchivedDate,
    string? Ref = null);

public sealed record MonicaCloudItemWriteRequest(
    int Type,
    string? FolderId,
    bool Favorite,
    string Key,
    string Data,
    bool Archived,
    string? LastKnownRevisionDate = null,
    string? Ref = null,
    string? FolderRef = null);

public sealed record MonicaCloudImportFolder(string Ref, string Name);

public sealed record MonicaCloudImportRequest(
    IReadOnlyList<MonicaCloudImportFolder> Folders,
    IReadOnlyList<MonicaCloudItemWriteRequest> Items);

public sealed record MonicaCloudImportFolderResult(string Ref, MonicaCloudFolderRecord Folder);

public sealed record MonicaCloudImportResponse(
    IReadOnlyList<MonicaCloudImportFolderResult> Folders,
    IReadOnlyList<MonicaCloudItemRecord> Items);

public sealed record MonicaCloudBulkRequest(
    string Action,
    IReadOnlyList<string> Ids,
    string? FolderId = null);

public sealed record MonicaCloudBulkResponse(int Affected);

public sealed record MonicaCloudTombstone(string Type, string Id, string DeletedAt);

public sealed record MonicaCloudSyncResponse(
    bool Full,
    string RevisionDate,
    MonicaCloudProfile Profile,
    IReadOnlyList<MonicaCloudFolderRecord> Folders,
    IReadOnlyList<MonicaCloudItemRecord> Items,
    IReadOnlyList<JsonElement> Sends,
    IReadOnlyList<MonicaCloudTombstone> Deleted);

public sealed record MonicaCloudErrorResponse(
    string? Error,
    string? Message,
    JsonElement? Current = null);

public sealed record MonicaCloudEmptyRequest;

public class MonicaCloudApiException : Exception
{
    public MonicaCloudApiException(int statusCode, string errorCode, string message)
        : base(message)
    {
        StatusCode = statusCode;
        ErrorCode = errorCode;
    }

    public int StatusCode { get; }
    public string ErrorCode { get; }
}

public sealed class MonicaCloudTwoFactorRequiredException : MonicaCloudApiException
{
    public MonicaCloudTwoFactorRequiredException(string message)
        : base(401, "two_factor_required", message)
    {
    }
}

public sealed class MonicaCloudEmailNotVerifiedException : MonicaCloudApiException
{
    public MonicaCloudEmailNotVerifiedException(string message)
        : base(403, "email_not_verified", message)
    {
    }
}

public sealed class MonicaCloudConflictException : MonicaCloudApiException
{
    public MonicaCloudConflictException(string message, MonicaCloudItemRecord? currentItem)
        : base(409, "conflict", message)
    {
        CurrentItem = currentItem;
    }

    public MonicaCloudItemRecord? CurrentItem { get; }
}

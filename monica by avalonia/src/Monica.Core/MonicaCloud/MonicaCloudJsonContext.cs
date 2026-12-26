using System.Text.Json.Serialization;

namespace Monica.Core.MonicaCloud;

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(MonicaCloudServerConfig))]
[JsonSerializable(typeof(MonicaCloudPreloginRequest))]
[JsonSerializable(typeof(MonicaCloudKdfResponse))]
[JsonSerializable(typeof(MonicaCloudRegisterRequest))]
[JsonSerializable(typeof(MonicaCloudRegisterResponse))]
[JsonSerializable(typeof(MonicaCloudDeviceInfo))]
[JsonSerializable(typeof(MonicaCloudPasswordTokenRequest))]
[JsonSerializable(typeof(MonicaCloudRefreshTokenRequest))]
[JsonSerializable(typeof(MonicaCloudTokenResponse))]
[JsonSerializable(typeof(MonicaCloudProfile))]
[JsonSerializable(typeof(MonicaCloudRevisionDateResponse))]
[JsonSerializable(typeof(MonicaCloudFolderRecord))]
[JsonSerializable(typeof(MonicaCloudFolderWriteRequest))]
[JsonSerializable(typeof(MonicaCloudAttachmentRecord))]
[JsonSerializable(typeof(MonicaCloudAttachmentRegisterRequest))]
[JsonSerializable(typeof(MonicaCloudAttachmentRegisterResponse))]
[JsonSerializable(typeof(MonicaCloudItemRecord))]
[JsonSerializable(typeof(MonicaCloudItemWriteRequest))]
[JsonSerializable(typeof(MonicaCloudImportRequest))]
[JsonSerializable(typeof(MonicaCloudImportResponse))]
[JsonSerializable(typeof(MonicaCloudBulkRequest))]
[JsonSerializable(typeof(MonicaCloudBulkResponse))]
[JsonSerializable(typeof(MonicaCloudSyncResponse))]
[JsonSerializable(typeof(MonicaCloudErrorResponse))]
[JsonSerializable(typeof(MonicaCloudEmptyRequest))]
public partial class MonicaCloudJsonContext : JsonSerializerContext
{
}

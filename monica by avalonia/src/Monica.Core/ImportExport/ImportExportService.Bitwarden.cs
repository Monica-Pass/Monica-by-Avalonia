using Monica.Core.Models;

namespace Monica.Core.ImportExport;

public sealed partial class ImportExportService
{
    private static readonly BitwardenJsonImporter BitwardenImporter = new();

    public bool IsEncryptedBitwardenJson(string json) =>
        BitwardenImporter.IsEncrypted(json);

    public BitwardenJsonImportSnapshot ImportBitwardenJson(string json) =>
        BitwardenImporter.Parse(json, password: null);

    public BitwardenJsonImportSnapshot ImportBitwardenJson(string json, string? password) =>
        BitwardenImporter.Parse(json, password);

    public string ExportBitwardenJson(
        IEnumerable<PasswordEntry> passwords,
        IEnumerable<SecureItem> secureItems,
        IEnumerable<Category>? categories = null,
        IReadOnlyDictionary<long, IReadOnlyList<CustomField>>? passwordCustomFields = null,
        IReadOnlyDictionary<long, IReadOnlyList<PasswordHistoryEntry>>? passwordHistory = null,
        string? encryptionPassword = null) =>
        BitwardenJsonExporter.Export(
            passwords,
            secureItems,
            categories,
            passwordCustomFields,
            passwordHistory,
            encryptionPassword);
}

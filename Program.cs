// ====================================================================================================
// 【ReleasePublisher 伺服器端發布打包與簽章工具】
// 職責：
//   1. 掃描指定發布目錄下的所有檔案，計算 SHA-256 雜湊與檔案大小。
//   2. 產生包含防回滾序號（Sequence）與版號的 release-manifest.json。
//   3. 使用 ECDSA P-256 私鑰對 manifest 進行數位簽章，產出 release-manifest.sig。
// ====================================================================================================

using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FolderSyncService.ReleasePublisher;

public static class Program
{
    public static int Main(string[] args)
    {
        Console.WriteLine("=== FolderSyncService Release Publisher ===");

        if (args.Length < 3 || args[0] is "-h" or "--help" or "/?")
        {
            PrintUsage();
            return 1;
        }

        string sourceDir = args[0];
        string privateKeyPath = args[1];
        string outputManifestPath = args[2];
        long sequence = args.Length > 3 && long.TryParse(args[3], out var parsedSeq) ? parsedSeq : DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        string version = args.Length > 4 ? args[4] : "1.0.0";

        try
        {
            if (!Directory.Exists(sourceDir))
            {
                Console.Error.WriteLine($"[錯誤] 找不到發布來源目錄：{sourceDir}");
                return 1;
            }

            if (!File.Exists(privateKeyPath))
            {
                Console.Error.WriteLine($"[錯誤] 找不到私鑰檔案：{privateKeyPath}");
                return 1;
            }

            Console.WriteLine($"[資訊] 正在掃描來源目錄：{sourceDir}");
            Console.WriteLine($"[資訊] 使用版號：{version}，防回滾序號 (Sequence)：{sequence}");

            // 1. 建立 manifest
            var manifest = new ReleaseManifest
            {
                SchemaVersion = 1,
                ReleaseSequence = sequence,
                ApplicationVersion = version,
                IssuedAtUtc = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"),
                Files = []
            };

            var sourceInfo = new DirectoryInfo(sourceDir);
            foreach (var filePath in sourceInfo.GetFiles("*.*", SearchOption.AllDirectories))
            {
                // 排除 manifest 自身與簽章檔
                string relativePath = Path.GetRelativePath(sourceDir, filePath.FullName).Replace('\\', '/');
                if (relativePath.Equals("release-manifest.json", StringComparison.OrdinalIgnoreCase) ||
                    relativePath.Equals("release-manifest.sig", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string sha256Hash = ComputeFileSha256(filePath.FullName);
                manifest.Files.Add(new ManifestFileEntry
                {
                    Path = relativePath,
                    Size = filePath.Length,
                    Sha256 = sha256Hash
                });

                Console.WriteLine($"  + 已納入：{relativePath} ({filePath.Length} bytes)");
            }

            // 2. 序列化為格式化的 JSON
            var jsonOptions = new JsonSerializerOptions { WriteIndented = true };
            string jsonContent = JsonSerializer.Serialize(manifest, jsonOptions);
            File.WriteAllText(outputManifestPath, jsonContent);
            Console.WriteLine($"[成功] 已產生 Manifest：{outputManifestPath}");

            // 3. 進行 ECDSA P-256 數位簽署
            string signaturePath = Path.ChangeExtension(outputManifestPath, ".sig");
            ManifestSigner.SignManifest(privateKeyPath, outputManifestPath, signaturePath);
            Console.WriteLine($"[成功] 已產生物理防偽簽章：{signaturePath}");

            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[嚴重錯誤] 打包與簽章失敗：{ex.Message}");
            return 1;
        }
    }

    private static string ComputeFileSha256(string filePath)
    {
        using var sha256 = SHA256.Create();
        using var fs = File.OpenRead(filePath);
        byte[] hashBytes = sha256.ComputeHash(fs);
        return Convert.ToHexString(hashBytes).ToLowerInvariant();
    }

    private static void PrintUsage()
    {
        Console.WriteLine("用法：");
        Console.WriteLine("  ReleasePublisher.exe <發布來源目錄> <私鑰路徑 (.pem)> <輸出 Manifest 路徑> [Sequence序號] [版號]");
        Console.WriteLine("範例：");
        Console.WriteLine("  ReleasePublisher.exe ./publish_staging ./certs/private_key.pem ./publish_staging/release-manifest.json 1002 1.1.0");
    }
}

// ==================================================================
// 資料結構模型
// ==================================================================

// 資料模型
public class ReleaseManifest
{
    [JsonPropertyName("schemaVersion")]
    public int SchemaVersion { get; set; }

    [JsonPropertyName("releaseSequence")]
    public long ReleaseSequence { get; set; }

    [JsonPropertyName("applicationVersion")]
    public string ApplicationVersion { get; set; } = "";

    [JsonPropertyName("issuedAtUtc")]
    public string IssuedAtUtc { get; set; } = "";

    [JsonPropertyName("files")]
    public List<ManifestFileEntry> Files { get; set; } = [];
}

public class ManifestFileEntry
{
    [JsonPropertyName("path")]
    public string Path { get; set; } = string.Empty;

    [JsonPropertyName("size")]
    public long Size { get; set; }

    [JsonPropertyName("sha256")]
    public string Sha256 { get; set; } = string.Empty;
}

// ==================================================================
// 簽章實作工具
// ==================================================================
public static class ManifestSigner
{
    public static void SignManifest(string privateKeyPemPath, string manifestPath, string signatureOutputPath)
    {
        using var ecdsa = ECDsa.Create();
        string pemContent = File.ReadAllText(privateKeyPemPath);
        ecdsa.ImportFromPem(pemContent);

        byte[] manifestBytes = File.ReadAllBytes(manifestPath);

        // 明確指定使用 Rfc3279DerSequence (DER) 格式進行簽署，與用戶端完美對齊
        byte[] signatureBytes = ecdsa.SignData(
            manifestBytes,
            HashAlgorithmName.SHA256,
            DSASignatureFormat.Rfc3279DerSequence
        );

        string base64Signature = Convert.ToBase64String(signatureBytes);
        File.WriteAllText(signatureOutputPath, base64Signature);

        string fileHash = Convert.ToHexString(SHA256.HashData(manifestBytes));
        Console.WriteLine($"[DEBUG 簽署端] 正在簽署的 Manifest 檔案 SHA-256: {fileHash}");
    }
}
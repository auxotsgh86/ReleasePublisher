// ====================================================================================================
// 【ReleasePublisher 伺服器端發布打包與簽章工具】
// 職責：
//   1. 掃描指定發布目錄下的所有檔案，計算 SHA-256 雜湊與檔案大小。
//   2. 產生包含防回滾序號（Sequence）與版號的 release-manifest.json。
//   3. 使用 ECDSA P-256 私鑰對 manifest 進行數位簽章，產出 release-manifest.sig。
//   4. 簽完立刻自我驗證；可用 --public-key 確認私鑰與用戶端的公鑰成對，
//      可用 --previous-manifest 確認序號比目前線上的清單大（避免所有用戶端判定為回滾）。
// ====================================================================================================

using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FolderSyncService.ReleasePublisher;

public static class Program
{
    private const string ManifestFileName = "release-manifest.json";
    private const string SignatureFileName = "release-manifest.sig";

    // 這些檔案常被 Windows / Office / 編輯器自動產生。它們會被簽進清單，但之後若被刪除或重新產生，
    // 用戶端會因為檔案不符或「未列於清單的額外檔案」而失敗，所以先警告。
    private static readonly string[] JunkNames = ["thumbs.db", "desktop.ini", ".ds_store"];

    public static int Main(string[] args)
    {
        Console.WriteLine("=== FolderSyncService Release Publisher ===");

        if (args.Length == 0 || args[0] is "-h" or "--help" or "/?")
        {
            PrintUsage();
            return args.Length == 0 ? 1 : 0;
        }

        // ---- 參數：位置參數 + 選用旗標 ----
        var positional = new List<string>();
        string? previousManifestPath = null;
        string? publicKeyPath = null;
        string? appVersion = null;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--previous-manifest" when i + 1 < args.Length:
                    previousManifestPath = args[++i];
                    break;
                case "--public-key" when i + 1 < args.Length:
                    publicKeyPath = args[++i];
                    break;
                case "--app-version" when i + 1 < args.Length:
                    appVersion = args[++i];
                    break;
                case "--previous-manifest":
                case "--public-key":
                case "--app-version":
                    Console.Error.WriteLine($"[錯誤] {args[i]} 後面要接檔案路徑。");
                    return 1;
                default:
                    positional.Add(args[i]);
                    break;
            }
        }

        if (positional.Count < 3)
        {
            PrintUsage();
            return 1;
        }

        string sourceDir = positional[0];
        string privateKeyPath = positional[1];
        string outputManifestPath = positional[2];
        bool sequenceGiven = positional.Count > 3;
        long sequence;
        if (sequenceGiven)
        {
            if (!long.TryParse(positional[3], out sequence) || sequence <= 0)
            {
                Console.Error.WriteLine($"[錯誤] Sequence 必須是大於 0 的整數，目前是：{positional[3]}");
                return 1;
            }
        }
        else
        {
            sequence = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        }
        string version = appVersion ?? (positional.Count > 4 ? positional[4] : "1.0.0");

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

            // ---- 防回滾：新序號必須大於目前線上的清單 ----
            if (previousManifestPath is not null)
            {
                long previous = ReadSequence(previousManifestPath);
                if (sequence <= previous)
                {
                    Console.Error.WriteLine(
                        $"[錯誤] 新序號 {sequence} 沒有大於目前線上清單的序號 {previous}。" +
                        "用戶端會把這次發佈當成回滾攻擊而拒絕。請不要指定序號（自動使用目前時間），或指定更大的序號。");
                    return 1;
                }
                Console.WriteLine($"[資訊] 序號檢查通過：{previous} → {sequence}");
            }
            else if (sequenceGiven && sequence < 1_000_000_000)
            {
                Console.WriteLine(
                    $"[警告] 指定的序號 {sequence} 遠小於預設的時間戳序號（約 {DateTimeOffset.UtcNow.ToUnixTimeSeconds()}）。" +
                    "若之前的發佈用的是預設序號，所有用戶端都會拒絕這次發佈。建議加 --previous-manifest 檢查。");
            }

            // ---- 清單要放在來源目錄的根目錄，用戶端才找得到 ----
            string fullSource = Path.GetFullPath(sourceDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string fullOutput = Path.GetFullPath(outputManifestPath);
            string? outputDir = Path.GetDirectoryName(fullOutput);
            var pathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (!string.Equals(outputDir, fullSource, pathComparison) ||
                !string.Equals(Path.GetFileName(fullOutput), ManifestFileName, StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine(
                    $"[警告] 清單沒有輸出到來源目錄的根目錄（{Path.Combine(fullSource, ManifestFileName)}）。" +
                    $"用戶端只會在同步目錄的根目錄找 {ManifestFileName} 與 {SignatureFileName}，上傳時要放到那裡。");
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

            var junk = new List<string>();
            var sourceInfo = new DirectoryInfo(sourceDir);
            foreach (var filePath in sourceInfo.GetFiles("*", SearchOption.AllDirectories)
                         .OrderBy(f => f.FullName, StringComparer.Ordinal))
            {
                // 排除 manifest 自身與簽章檔
                string relativePath = Path.GetRelativePath(sourceDir, filePath.FullName).Replace('\\', '/');
                if (relativePath.Equals(ManifestFileName, StringComparison.OrdinalIgnoreCase) ||
                    relativePath.Equals(SignatureFileName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string name = filePath.Name.ToLowerInvariant();
                if (JunkNames.Contains(name) || name.StartsWith("~$", StringComparison.Ordinal) || name.EndsWith(".tmp", StringComparison.Ordinal))
                    junk.Add(relativePath);

                string sha256Hash = ComputeFileSha256(filePath.FullName);
                manifest.Files.Add(new ManifestFileEntry
                {
                    Path = relativePath,
                    Size = filePath.Length,
                    Sha256 = sha256Hash
                });

                Console.WriteLine($"  + 已納入：{relativePath} ({filePath.Length} bytes)");
            }

            if (manifest.Files.Count == 0)
            {
                Console.Error.WriteLine("[錯誤] 來源目錄沒有任何檔案，不產生空的發佈清單。");
                return 1;
            }

            foreach (var j in junk)
            {
                Console.WriteLine($"[警告] 疑似暫存或系統自動產生的檔案：{j}。" +
                                  "它之後若被刪除或改變，用戶端會同步失敗。建議刪除後重新簽署。");
            }

            // 2. 序列化為格式化的 JSON
            var jsonOptions = new JsonSerializerOptions { WriteIndented = true };
            string jsonContent = JsonSerializer.Serialize(manifest, jsonOptions);
            File.WriteAllText(outputManifestPath, jsonContent);
            Console.WriteLine($"[成功] 已產生 Manifest：{outputManifestPath}（{manifest.Files.Count} 個檔案）");

            // 3. 進行 ECDSA P-256 數位簽署
            string signaturePath = Path.ChangeExtension(outputManifestPath, ".sig");
            ManifestSigner.SignManifest(privateKeyPath, outputManifestPath, signaturePath);
            Console.WriteLine($"[成功] 已產生數位簽章：{signaturePath}");

            // 4. 自我驗證：用私鑰導出的公鑰驗證；有給 --public-key 時，再用用戶端那把公鑰驗證
            string derivedFingerprint = ManifestSigner.Verify(privateKeyPath, isPrivateKey: true, outputManifestPath, signaturePath);
            Console.WriteLine($"[成功] 簽章自我驗證通過。私鑰對應的公鑰指紋（SHA-256）：{derivedFingerprint}");

            if (publicKeyPath is not null)
            {
                if (!File.Exists(publicKeyPath))
                {
                    Console.Error.WriteLine($"[錯誤] 找不到公鑰檔案：{publicKeyPath}");
                    return 1;
                }

                string clientFingerprint;
                try
                {
                    clientFingerprint = ManifestSigner.Verify(publicKeyPath, isPrivateKey: false, outputManifestPath, signaturePath);
                }
                catch (CryptographicException)
                {
                    Console.Error.WriteLine(
                        $"[錯誤] 用 {publicKeyPath} 驗證簽章失敗：私鑰和這把公鑰不是同一對。" +
                        "用戶端拿這把公鑰驗證時會全部失敗，請確認用的是正確的私鑰。");
                    return 1;
                }
                Console.WriteLine($"[成功] 用戶端公鑰驗證通過（指紋 {clientFingerprint}）。");
            }
            else
            {
                Console.WriteLine("[提示] 加上 --public-key <release-public.pem> 可以確認私鑰和用戶端的公鑰是同一對。");
            }

            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[嚴重錯誤] 打包與簽章失敗：{ex.Message}");
            return 1;
        }
    }

    private static long ReadSequence(string manifestPath)
    {
        if (!File.Exists(manifestPath))
            throw new FileNotFoundException($"找不到 --previous-manifest 指定的清單：{manifestPath}");

        using var doc = JsonDocument.Parse(File.ReadAllBytes(manifestPath));
        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            if (prop.Name.Equals("releaseSequence", StringComparison.OrdinalIgnoreCase) && prop.Value.TryGetInt64(out var seq))
                return seq;
        }
        throw new InvalidDataException($"--previous-manifest 指定的檔案沒有 releaseSequence：{manifestPath}");
    }

    private static string ComputeFileSha256(string filePath)
    {
        using var fs = File.OpenRead(filePath);
        return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
    }

    private static void PrintUsage()
    {
        Console.WriteLine("用法：");
        Console.WriteLine("  ReleasePublisher.exe <發布來源目錄> <私鑰路徑 (.pem)> <輸出 Manifest 路徑> [Sequence序號] [版號]");
        Console.WriteLine("                       [--previous-manifest <目前線上的 release-manifest.json>]");
        Console.WriteLine("                       [--public-key <用戶端的 release-public.pem>] [--app-version <版號>]");
        Console.WriteLine();
        Console.WriteLine("  Sequence 不填 = 目前的 UTC 時間戳（建議一律不填）。");
        Console.WriteLine("  --previous-manifest：確認新序號比目前線上的清單大，否則中止。");
        Console.WriteLine("  --public-key：簽完後用這把公鑰驗證，確認私鑰和用戶端的公鑰是同一對。");
        Console.WriteLine("  --app-version：版號（不用另外填序號）。");
        Console.WriteLine();
        Console.WriteLine("範例：");
        Console.WriteLine("  ReleasePublisher.exe D:\\release\\His2Utilities D:\\keys\\release-private.pem D:\\release\\His2Utilities\\release-manifest.json --previous-manifest D:\\release\\current-manifest.json --public-key D:\\keys\\release-public.pem");
    }
}

// ==================================================================
// 資料結構模型
// ==================================================================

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
// 簽章與驗證
// ==================================================================
public static class ManifestSigner
{
    public static void SignManifest(string privateKeyPemPath, string manifestPath, string signatureOutputPath)
    {
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportFromPem(File.ReadAllText(privateKeyPemPath));

        byte[] manifestBytes = File.ReadAllBytes(manifestPath);

        // 使用 Rfc3279DerSequence (DER) 格式簽署，與用戶端 FolderSyncService 的 ReleaseVerifier 一致
        byte[] signatureBytes = ecdsa.SignData(
            manifestBytes,
            HashAlgorithmName.SHA256,
            DSASignatureFormat.Rfc3279DerSequence);

        File.WriteAllText(signatureOutputPath, Convert.ToBase64String(signatureBytes));

        Console.WriteLine($"[資訊] Manifest 檔案 SHA-256：{Convert.ToHexString(SHA256.HashData(manifestBytes)).ToLowerInvariant()}");
    }

    /// <summary>
    /// 用 PEM 金鑰（私鑰會導出公鑰）以用戶端相同的方式驗證簽章；成功時回傳公鑰指紋（SubjectPublicKeyInfo 的 SHA-256），
    /// 失敗時丟出 CryptographicException。
    /// </summary>
    public static string Verify(string keyPemPath, bool isPrivateKey, string manifestPath, string signaturePath)
    {
        using var source = ECDsa.Create();
        source.ImportFromPem(File.ReadAllText(keyPemPath));
        byte[] spki = source.ExportSubjectPublicKeyInfo();

        using var verifier = ECDsa.Create();
        verifier.ImportSubjectPublicKeyInfo(spki, out _);

        byte[] manifestBytes = File.ReadAllBytes(manifestPath);
        byte[] signatureBytes = Convert.FromBase64String(File.ReadAllText(signaturePath).Trim());
        if (!verifier.VerifyData(manifestBytes, signatureBytes, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence))
            throw new CryptographicException(isPrivateKey ? "簽章自我驗證失敗。" : "公鑰驗證簽章失敗。");

        return Convert.ToHexString(SHA256.HashData(spki)).ToLowerInvariant();
    }
}

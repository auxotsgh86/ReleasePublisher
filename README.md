

---

# 📦 FolderSyncService Release Publisher

`ReleasePublisher` 是 `FolderSyncService` 的伺服器端打包與數位簽署工具。它負責在發布新版本時，自動掃描目錄、計算檔案 `SHA-256` 雜湊、產生防回滾序號與版號，並透過 **ECDSA P-256** 私鑰對版本清單進行數位簽署，確保用戶端（`FolderSyncService`）在背景同步時能完成五步驟安全發佈驗證。

---

## 🛠️ 功能特點

1. **自動掃描與雜湊**：遞迴掃描指定目錄下的所有檔案，自動排除 `release-manifest.json` 與 `.sig` 自身，計算並記錄每個檔案的正確大小與 `SHA-256`。
2. **防回滾機制**：支援防回滾序號（`Sequence`），確保用戶端不會被惡意降版或誤用舊版。
3. **密碼學簽章**：透過 .NET 內建的 ECDSA P-256 私鑰產生物理防偽簽章（`.sig`），防範中間人竄改。
4. **極簡協作**：不依賴複雜的第三方加解密軟體（如 GnuPG / Kleopatra），支援跨平台直接打包。

---

## 🔑 前置作業：產生金鑰對（僅需執行一次）

在正式發布伺服器或憑證管理端，利用 OpenSSL 產生一組 ECDSA P-256 憑證：

```bash
# 1. 產生私鑰 (private_key.pem) - 請妥善保管，絕不外洩
openssl ecparam -name prime256v1 -genkey -noout -out private_key.pem

# 2. 導出公鑰 (release-public.pem) - 需部署至所有用戶端 FolderSyncService 的 cert/ 目錄下
openssl ec -in private_key.pem -pubout -out release-public.pem

```

---

## 🚀 使用方式

編譯完成後，透過命令列執行 `ReleasePublisher.exe`：

```powershell
.\ReleasePublisher.exe <發布來源目錄> <私鑰路徑 (.pem)> <輸出 Manifest 路徑> [Sequence 序號] [版號]

```

### 參數說明

| 參數 | 必填 | 說明 | 範例 |
| --- | --- | --- | --- |
| **發布來源目錄** | ✅ | 準備打包上線的檔案根目錄 | `D:\builds\v1.1.0` |
| **私鑰路徑** | ✅ | 發布端私鑰的絕對或相對路徑 | `D:\certs\private_key.pem` |
| **輸出 Manifest 路徑** | ✅ | 產生的 `release-manifest.json` 存放位置 | `D:\builds\v1.1.0\release-manifest.json` |
| **Sequence 序號** | ❌ | 防回滾遞增數字（預設自動帶入當前 UTC 時間戳記） | `1002` |
| **版號** | ❌ | 語義化版本字串（預設 `"1.0.0"`） | `"1.1.0"` |

---

## 💡 執行範例

### 範例 1：使用預設序號與版號（最簡便）

```powershell
.\ReleasePublisher.exe "D:\publish_staging" "D:\certs\private_key.pem" "D:\publish_staging\release-manifest.json"

```

### 範例 2：指定防回滾序號與版號

```powershell
.\ReleasePublisher.exe "D:\publish_staging" "D:\certs\private_key.pem" "D:\publish_staging\release-manifest.json" 1005 "1.2.0"

```

執行成功後，會在目標輸出目錄同時產生：

* **`release-manifest.json`**（檔案清單與雜湊）
* **`release-manifest.sig`**（ECDSA 數位簽章）

之後即可將整包資料推送到 rsync 伺服器，供用戶端的 `FolderSyncService` 進行自動同步與五步驟安全驗證！
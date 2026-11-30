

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
.\ReleasePublisher.exe <發布來源目錄> <私鑰路徑 (.pem)> <輸出 Manifest 路徑> [Sequence 序號] [版號] `
    [--previous-manifest <目前線上的 release-manifest.json>] [--public-key <用戶端的 release-public.pem>] [--app-version <版號>]
```

### 參數說明

| 參數 | 必填 | 說明 | 範例 |
| --- | --- | --- | --- |
| **發布來源目錄** | ✅ | 準備上線的檔案根目錄，內容要和上傳到伺服器的**完全一致** | `D:\release\His2Utilities` |
| **私鑰路徑** | ✅ | 發布端私鑰。建議放在專案資料夾以外 | `D:\keys\release-private.pem` |
| **輸出 Manifest 路徑** | ✅ | 必須是來源目錄根目錄下的 `release-manifest.json`，用戶端只在那裡找 | `D:\release\His2Utilities\release-manifest.json` |
| **Sequence 序號** | ❌ | 防回滾序號，**建議一律不填**（自動使用目前 UTC 時間戳） | |
| **版號** | ❌ | 版本字串（預設 `"1.0.0"`）。建議改用 `--app-version`，就不必同時填序號 | `"1.1.0"` |
| `--app-version` | ❌ | 版號，不必另外填序號 | `1.1.0` |
| `--previous-manifest` | ❌ | 目前線上的清單。新序號沒有比它大就中止 | `D:\release\current-manifest.json` |
| `--public-key` | ❌ | 用戶端的公鑰。簽完後用它驗證，確認私鑰和公鑰成對 | `D:\keys\release-public.pem` |

> ⚠️ **序號只能往上**：用戶端會記住套用過的最高序號，收到較小的序號會當成回滾攻擊而**永久拒絕**。
> 預設序號是 Unix 時間戳（約 17 億），之後若手動指定 `1005` 這類小數字，所有用戶端都會停止更新。
> 一律不填序號、或加 `--previous-manifest` 讓工具幫你檢查，就不會出錯。

---

## 💡 執行範例

### 範例 1：建議用法（自動序號 + 檢查序號 + 檢查公鑰）

```powershell
.\ReleasePublisher.exe "D:\release\His2Utilities" "D:\keys\release-private.pem" "D:\release\His2Utilities\release-manifest.json" `
    --previous-manifest "D:\release\current-manifest.json" --public-key "D:\keys\release-public.pem" --app-version 1.1.0
```

### 範例 2：最簡用法

```powershell
.\ReleasePublisher.exe "D:\release\His2Utilities" "D:\keys\release-private.pem" "D:\release\His2Utilities\release-manifest.json"
```

執行成功後，會在來源目錄同時產生：

* **`release-manifest.json`**（檔案清單與雜湊）
* **`release-manifest.sig`**（ECDSA 數位簽章）

工具也會提醒：

* 清單沒有輸出在來源目錄根目錄時發出警告。
* 疑似暫存或系統檔案（`Thumbs.db`、`desktop.ini`、`~$*`、`*.tmp`）被簽進清單時發出警告。它們之後若被刪除或改變，用戶端會同步失敗。
* 簽完一定會自我驗證，並印出公鑰指紋；有給 `--public-key` 時，私鑰和公鑰不成對就以錯誤結束。

## 📤 上傳到伺服器

用戶端會拒絕「清單上沒有列出的檔案」（永久性錯誤），所以伺服器上的同步目錄必須和簽署的來源目錄**完全一致**：

1. 先上傳檔案，並刪除伺服器上新版已經沒有的檔案（例如 `rsync -rlt --delete --exclude=release-manifest.*`）。
2. **最後**才上傳 `release-manifest.json` 與 `release-manifest.sig`。

完整流程見 FolderSyncService repo 的 `docs/發佈流程.md`。

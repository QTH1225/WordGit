# Disclaimer & License

::: warning Translation notice
This page is an English translation provided for convenience. In case of any discrepancy or inconsistency between the English and Chinese versions, the [Chinese version](/reference/disclaimer) shall prevail.
:::

## WordGit Add-in Disclaimer

**Effective date**: November 26, 2026  
**Applies to**: all users who download, install or use this software

Before using this add-in (hereinafter "the Software"), please read and understand the following statement carefully. By installing or using the Software, you are deemed to have fully understood and agreed to the entire content of this statement.

### 1. Open-Source Software Provided "As Is"

The Software is an open-source project (licensed under `GPL-3.0-only`) and is provided "as is". The developers make no express or implied warranty that the Software is entirely free of defects, will operate without interruption, or is fully fit for your particular purpose. The developers accept no legal liability for any direct or indirect loss arising from your use of, or inability to use, the Software.

### 2. Data Safety and Backups (Essential)

**The Software directly reads, modifies, overwrites and rolls back versions of your local Word / WPS documents.**

- **Make a habit of backing up regularly.** Before key operations such as switching branches, restoring old versions or merging returned drafts, we recommend manually backing up the working document or the entire data folder.
- The developers are not liable for compensation for document corruption, content loss or damage to version history caused by software bugs, unexpected crashes, abnormal system environments or user error.
- The Software makes a best effort to provide temporary backups and crash recovery when switching branches or restoring old versions, but this is no substitute for your own independent backups.

### 3. Cloud-Sync Folders and Environment Limitations

- Please strictly follow the documentation's advice and **never** use a cloud-drive folder that is constantly auto-syncing (such as OneDrive, SharePoint or Nutstore (坚果云)) as the working folder for documents on which you switch branches or perform merges. A cloud drive's file locking and sync mechanisms can easily conflict with low-level write operations, causing merges to fail or files to be overwritten.
- The Software accepts no responsibility for sync conflicts or version confusion caused by not following the path recommendations.

### 4. Third-Party Services and Network Environment

- The Software can communicate with GitHub, Gitee, self-hosted Git servers and AI endpoints that you configure yourself. You bear the risks arising from your network environment, third-party service outages, permission configuration or changes in platform policies.
- The local core engine listens only on `127.0.0.1` for local communication. The developers accept no responsibility for problems caused by malware on the device, firewall blocking or port conflicts.

### 5. Collaboration and Merge Risks

- **Merge Returned Draft** and branch merges rely on the native tracked-changes and compare features of Word / WPS. When handling merged drafts that contain many tracked changes or complex comments, always review them carefully by hand before confirming completion.

### 6. Environment Compatibility

- The Software is primarily regression-tested on Windows 10 / 11 x64 and on tested versions of Word / WPS. Technical support is not promised for problems that occur in unverified environments (such as environments with special enterprise policies or unofficially modified office software).

---

## Open-Source License

Copyright © 2026 [QTH1225](https://github.com/QTH1225).

This project is released under the **GNU General Public License v3.0 (SPDX: `GPL-3.0-only`)**. Use, modification and redistribution must comply with the [LICENSE](https://github.com/QTH1225/WordGit/blob/main/LICENSE) in the repository root; when distributing installers, you must also provide the complete source code and build scripts for the corresponding version.

### WordGit Add-in Disclaimer

**Effective Date:** November 26, 2026\
**Applies To:** All users who download, install, or use this add-in

**Translation Notice:** This English version is provided for convenience. In case of any discrepancy or inconsistency between the English and Chinese versions, the Chinese version shall prevail.

Before using this add-in (hereafter "the Software"), please read and understand this disclaimer carefully. Installing or using the Software means you have fully understood and agreed to all terms below.

#### 1. Open-Source Software Provided "As-Is"

The Software is an open-source project (licensed under GPL-3.0-only) provided on an "As-Is" basis. The developer makes no express or implied warranties that the Software is completely defect-free, uninterrupted, or fit for any specific purpose. The developer shall not be liable for any direct or indirect losses arising from the use or inability to use the Software.

#### 2. Data Safety and Backups (Important)

**The Software directly reads, modifies, replaces, and restores your local Word/WPS documents.**

- **Keep regular backups.** Before using advanced operations (such as switching branches, restoring an older version, or merging returned drafts), manually back up your original document or data directory.
- The developer is not responsible for document corruption, data loss, or history damage caused by software bugs, unexpected crashes, system anomalies, or user mistakes.
- While the Software creates temporary backups and supports crash recovery when switching branches or restoring versions, these do not replace your own backup routine.

#### 3. Cloud Sync Folders and Environment Limits

- **Path restriction:** Follow the official documentation and **do not** use an actively synced cloud folder (such as OneDrive, SharePoint, or Nutstore) as the working folder when switching branches or merging documents. Cloud file locking and sync engines can conflict with Git's underlying write operations, causing merge failures or unexpected overwrites.
- The Software assumes no responsibility for sync conflicts or version mix-ups resulting from ignoring official path guidance.

#### 4. Third-Party Services and Network Environment

- The Software can communicate with third-party Git hosting platforms such as GitHub and Gitee. You are responsible for sync failures, data exposure, or service interruptions caused by network conditions, third-party outages, credential misconfiguration, or platform policy changes.
- The core kernel runs a local HTTP service on `127.0.0.1` strictly for local communication. The developer is not responsible for service failures caused by malware, firewall rules, or port conflicts on your device.

#### 5. Collaboration and Merge Risks

- Git's distributed workflow can introduce complex conflicts across collaborators. The Software's "Returned Draft Merge" and "Merge Branch" features rely on Word/WPS native Track Changes.
- Always carefully review merged drafts containing extensive tracked changes or comments. The developer is not liable for omitted revisions or lost comments caused by automated merge limitations.

#### 6. Environment Compatibility

- The Software is primarily tested on Windows 10/11 x64 with supported versions of Microsoft Word and WPS Writer. Technical support or fixes are not guaranteed in untested environments (such as 32-bit Office, restrictive enterprise policies, or unofficially modified software).

#### 7. Feedback and Bug Reports

If you encounter any data-safety issues or bugs while using the Software, please report them on GitHub Issues. Your feedback helps keep this open-source project improving.

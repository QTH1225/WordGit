# 贡献指南（Contributing to WordGit）

感谢你关注并愿意参与 **WordGit** 的共建！无论是反馈 Bug、提出功能建议、完善中英文文档与翻译，还是提交代码改进，都非常欢迎。

全部项目贡献者名单见 GitHub [Contributors](https://github.com/QTH1225/WordGit/graphs/contributors)。

---

## 1. 反馈问题与提出建议（Issues）

提交前请先检索已有的 [Issues](https://github.com/QTH1225/WordGit/issues)，避免重复提交：

- **报告 Bug**：请通过 [Bug 反馈模板](https://github.com/QTH1225/WordGit/issues/new/choose) 提供 WordGit 版本、操作系统、Word / WPS 版本与复现步骤。
  - 强烈建议在插件中点击 **WordGit → 设置 → 更新与诊断 → 导出诊断包**，将生成的脱敏 `.zip` 一并附上（已自动去除用户目录、口令、API Key 与远程凭据，不含任何文档内容）。
  - **切勿上传**包含个人隐私的真实稿件、`repositories` 或未经脱敏的日志文件。
- **功能建议**：请描述具体写作或协作场景、当前痛点以及期望的交互方式。

---

## 2. 提交代码与 Pull Request 流程

1. **Fork 仓库并基于 `dev` 分支开发**：
   - `main` 分支对应已发布的稳定版本；日常开发与新功能请基于 `dev` 分支切出特性或修复分支（如 `feat/...`、`fix/...`、`docs/...`）。
2. **保持改动聚焦、提交说明清晰**：
   - 单次 PR 尽量只解决一个明确问题或功能点，关联 Issue 时在 PR 描述中注明 `Closes #<编号>`。
3. **遵循项目约定**：
   - **唯一来源生成**：功能区布局定义在 `shared/ribbon.json`，界面与内核多语言文案定义在 `shared/i18n/zh-CN/ui.json` 与 `shared/i18n/en/ui.json`。修改后必须运行 `node scripts/generate-ui.js` 重新生成同步文件，切勿手改 `.g.cs` 或 `addins/wps/js/strings.js` / `ribbon*.xml`。
   - **中英双语同步**：新增界面文案或文档页面时，请同步补齐简体中文与英文版本。
   - **C# 5 兼容性**：`addins/word/`、`addins/installer/` 与 `tests/` 下的 C# 代码使用 .NET Framework 4.8 `csc.exe /langversion:5` 编译，请避免使用 C# 6+ 语法（如 `$""` 字符串插值、`?.` 空条件运算符、`nameof` 等）。
   - **PowerShell 脚本编码**：包含中文字符的 `.ps1` 脚本必须保存为 **带 BOM 的 UTF-8**（Windows PowerShell 5.1 要求）。
   - **文档安全红线**：涉及原稿替换（切换分支、恢复旧版、拉取、完成合并）或仓库存储格式的改动，必须保持两段式原子替换与崩溃恢复日志兼容，并在 PR 中明确说明对既有历史仓库的兼容性。
4. **提交 Pull Request**：
   - 向仓库的 `dev` 分支发起 PR，按 `.github/pull_request_template.md` 勾选影响范围与验证项。

---

## 3. 本地开发环境与提交前验证

详细架构与开发指引请参见 [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md)。提交 PR 前建议按改动范围运行以下检查：

```powershell
# 1. 界面生成文件一致性与 WPS 加载项脚本测试
node scripts/generate-ui.js --check
node addins/wps/test/updates.js

# 2. Rust 内核代码检查与测试
cargo clippy --locked --workspace --all-targets -- -D warnings
cargo test --locked --workspace

# 3. Word 插件编译与界面 / 首帧 / 更新测试（Windows）
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\build.ps1 -Test -UiTest -PaneTest

# 4. 涉及安装包或版本变更时，构建并测试 Windows 安装包
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\package.ps1 -Test

# 5. 涉及官网文档修改时，验证 VitePress 构建
npm --prefix website run docs:build
```

---

## 4. 开源许可

WordGit 采用 **GNU General Public License v3.0（`GPL-3.0-only`）** 开源协议，详情请阅读仓库根目录的 [LICENSE](LICENSE)。向本仓库提交 Pull Request 即表示你同意你的贡献按照 `GPL-3.0-only` 许可协议发布。

---

## Contributing (English Summary)

Contributions of all kinds — bug reports, feature proposals, translations, docs, and code — are welcome!

- **Bug reports**: Open an [Issue](https://github.com/QTH1225/WordGit/issues/new/choose) and attach the redacted archive from **WordGit → Settings → Updates & Diagnostics → Export Diagnostics** (never upload private documents or raw credentials).
- **Pull Requests**: Fork the repo, branch off `dev`, keep PRs focused, and open your PR targeting `dev`.
- **Key conventions**:
  - Edit `shared/ribbon.json` and `shared/i18n/*/ui.json` (never generated files directly), then run `node scripts/generate-ui.js`.
  - Keep `addins/word/`, `addins/installer/`, and `tests/` strictly **C# 5** compatible (`.NET Framework 4.8 csc.exe /langversion:5`).
  - Keep Chinese and English UI strings and website docs in sync.
  - Run the checks listed above (`generate-ui.js --check`, `cargo clippy`, `cargo test`, `scripts/build.ps1 -Test -UiTest -PaneTest`, `npm --prefix website run docs:build`) before submitting.
- **License**: All contributions are licensed under `GPL-3.0-only` (see [LICENSE](LICENSE)). Full contributor list: [GitHub Contributors](https://github.com/QTH1225/WordGit/graphs/contributors).

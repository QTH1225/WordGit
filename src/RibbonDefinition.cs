using System;

namespace WordGit
{
    // Ribbon XML layout for Word (native Office imageMso icons) and WPS (embedded PNG callbacks).
    internal static class RibbonDefinition
    {
        internal static string Markup(bool nativeIcons)
        {
            // Keep 2-3 character captions on one line; break every 4-character caption evenly after the 2nd character.
            var markup = @"<customUI xmlns=""http://schemas.microsoft.com/office/2006/01/customui"">
<ribbon><tabs><tab id=""WordGitTab"" label=""WordGit"">
  <group id=""WordGitVersions"" label=""本地提交"">
    <button id=""WordGitCommit"" label=""提交&#xA;版本"" size=""large"" imageMso=""FileSave"" onAction=""OnCommit"" supertip=""保存当前文档并创建本地 Git 提交。"" />
    <button id=""WordGitHistory"" label=""提&#x2060;交&#x2060;图"" size=""large"" imageMso=""ViewOutlineView"" onAction=""OnHistory"" supertip=""在 Word 右侧查看分支和提交记录，预览或对比历史版本。"" />
    <button id=""WordGitPreview"" label=""预览&#xA;版本"" size=""large"" imageMso=""FilePrintPreview"" onAction=""OnPreview"" supertip=""选一个历史版本，在 Word 中只读打开。"" />
  </group>
  <group id=""WordGitBranches"" label=""分支"">
    <button id=""WordGitCreateBranch"" label=""新建&#xA;分支"" size=""large"" imageMso=""FileNew"" onAction=""OnCreateBranch"" supertip=""选择起始版本并输入新分支名称。"" />
    <button id=""WordGitSwitchBranch"" label=""切换&#xA;分支"" size=""large"" imageMso=""WindowSwitchWindowsMenuWord"" onAction=""OnSwitchBranch"" supertip=""选择要切换到的本地分支。"" />
    <button id=""WordGitMergeBranch"" label=""合并&#xA;分支"" size=""large"" imageMso=""ReviewAcceptChange"" onAction=""OnMergeBranch"" supertip=""将所选分支合入当前分支，先在 Word 中审阅修订。"" />
    <button id=""WordGitDeleteBranch"" label=""删除&#xA;分支"" size=""large"" imageMso=""ReviewRejectChange"" onAction=""OnDeleteBranch"" supertip=""删除已经合入当前分支的其他本地分支。"" />
  </group>
  <group id=""WordGitReview"" label=""比较与审阅"">
    <button id=""WordGitImportReview"" label=""返稿&#xA;合并"" size=""large"" imageMso=""FileOpen"" onAction=""OnImportReview"" supertip=""选择送审版本和返稿文件，生成 Word 修订合并稿，可选择将原始返稿保存为独立分支。"" />
    <button id=""WordGitCompare"" label=""对比&#xA;版本"" size=""large"" imageMso=""ReviewCompareMenu"" onAction=""OnCompare"" supertip=""选一版与当前稿对比，或按 Ctrl 选两版对比。"" />
  </group>
  <group id=""WordGitWorkspaceGroup"" label=""项目管理"">
    <button id=""WordGitWorkspace"" label=""项目&#xA;管理"" size=""large"" imageMso=""FileOpen"" onAction=""OnWorkspace"" supertip=""在左侧浏览项目目录和已打开的文档。"" />
    <button id=""WordGitProject"" label=""项目&#xA;概览"" size=""large"" imageMso=""TableSelect"" onAction=""OnProject"" supertip=""设为 WordGit 项目，或查看稿件版本状态并同步整个项目。"" />
  </group>
  <group id=""WordGitRemote"" label=""远程协作"">
    <button id=""WordGitLinkRemote"" label=""关联&#xA;仓库"" size=""large"" imageMso=""HyperlinkInsert"" onAction=""OnLinkRemote"" supertip=""为当前稿件（在项目中时为整个项目）关联 GitHub、Gitee 或自建 Git 服务器上的仓库并获取远程历史。"" />
    <button id=""WordGitCloneRemote"" label=""克隆&#xA;仓库"" size=""large"" imageMso=""FileOpen"" onAction=""OnCloneRemote"" supertip=""把远程 WordGit 仓库克隆到所选文件夹：项目还原全部稿件和目录结构，单份稿件还原为一个 DOCX。"" />
    <button id=""WordGitFetchRemote"" label=""获&#x2060;取"" size=""large"" imageMso=""Refresh"" onAction=""OnFetchRemote"" supertip=""下载远程提交和分支，不改动当前文档。"" />
    <button id=""WordGitPullRemote"" label=""拉&#x2060;取"" size=""large"" imageMso=""FileOpen"" onAction=""OnPullRemote"" supertip=""获取后更新当前稿；双方有修改时生成 Word 修订合并稿。"" />
    <button id=""WordGitPushRemote"" label=""推&#x2060;送"" size=""large"" imageMso=""FileSave"" onAction=""OnPushRemote"" supertip=""推送当前分支已经提交的版本。服务器拒绝非快进更新时请先拉取。"" />
  </group>
  <group id=""WordGitRetrieve"" label=""取回版本"">
    <button id=""WordGitExport"" label=""另存&#xA;旧版"" size=""large"" imageMso=""FileSaveAs"" onAction=""OnExport"" supertip=""将所选版本另存为新的 Word 文档。"" />
    <button id=""WordGitRestore"" label=""恢复&#xA;旧版"" size=""large"" imageMso=""Undo"" onAction=""OnRestore"" supertip=""将历史版本恢复为当前稿，并记录一次新提交。"" />
  </group>
  <group id=""WordGitInformation"" label=""关于与更新"">
    <button id=""WordGitDataDirectory"" label=""数据&#xA;目录"" size=""large"" imageMso=""FileOpen"" onAction=""OnDataDirectory"" supertip=""查看或更改提交历史的存放目录。"" />
    <button id=""WordGitAbout"" label=""WordGit {WordGitVersion}"" size=""large"" imageMso=""FileProperties"" onAction=""OnAbout"" getEnabled=""OnWordGitTabShown"" supertip=""查看版本、检查更新、作者和项目链接。"" />
  </group>
</tab></tabs></ribbon></customUI>"
                .Replace("{WordGitVersion}", AppInfo.DisplayVersion);
            return nativeIcons ? markup : RibbonIcons.ForWps(markup);
        }
    }
}

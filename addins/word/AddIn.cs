using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

[assembly: ComVisible(false)]
[assembly: System.Reflection.AssemblyVersion("0.15.2.0")]
[assembly: System.Reflection.AssemblyFileVersion("0.15.2.0")]
[assembly: System.Reflection.AssemblyInformationalVersion("0.15.2")]
[assembly: System.Reflection.AssemblyProduct("WordGit")]
[assembly: System.Reflection.AssemblyTitle("WordGit Word 版本管理插件")]

namespace WordGit
{
    [ComImport, Guid("B65AD801-ABAF-11D0-BB8B-00A0C90F2744"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    public interface IDTExtensibility2
    {
        [DispId(1)] void OnConnection([MarshalAs(UnmanagedType.IDispatch)] object application, int mode,
            [MarshalAs(UnmanagedType.IDispatch)] object instance, [MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_VARIANT)] ref Array custom);
        [DispId(2)] void OnDisconnection(int mode, [MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_VARIANT)] ref Array custom);
        [DispId(3)] void OnAddInsUpdate([MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_VARIANT)] ref Array custom);
        [DispId(4)] void OnStartupComplete([MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_VARIANT)] ref Array custom);
        [DispId(5)] void OnBeginShutdown([MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_VARIANT)] ref Array custom);
    }

    [ComImport, Guid("000C0395-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    public interface IRibbonControl
    {
        [DispId(1)] string Id { [return: MarshalAs(UnmanagedType.BStr)] get; }
        [DispId(2)] object Context { [return: MarshalAs(UnmanagedType.IDispatch)] get; }
        [DispId(3)] string Tag { [return: MarshalAs(UnmanagedType.BStr)] get; }
    }

    [ComImport, Guid("000C0396-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    public interface IRibbonExtensibility
    {
        [DispId(1)]
        [return: MarshalAs(UnmanagedType.BStr)]
        string GetCustomUI([MarshalAs(UnmanagedType.BStr)] string ribbonId);
    }

    [ComImport, Guid("000C03A7-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    public interface IRibbonUI
    {
        [DispId(1)] void Invalidate();
        [DispId(2)] void InvalidateControl([MarshalAs(UnmanagedType.BStr)] string controlId);
    }

    // Ribbon callbacks (shared/ribbon.json names them). DispIds stay fixed and are never reused: 7
    // (OnMergeReview) and 14 (OnCheckUpdates) belonged to callbacks without a button and were removed;
    // 21 (OnDataDirectory) was replaced by the Settings button (26), which includes the data directory.
    [ComVisible(true), Guid("C899209F-FEEC-43D3-A795-8CBA4C979E96"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
    public interface IWordGitActions
    {
        [DispId(1)] void OnCommit([MarshalAs(UnmanagedType.IDispatch)] object control);
        [DispId(2)] void OnHistory([MarshalAs(UnmanagedType.IDispatch)] object control);
        [DispId(3)] void OnPreview([MarshalAs(UnmanagedType.IDispatch)] object control);
        [DispId(4)] void OnCompare([MarshalAs(UnmanagedType.IDispatch)] object control);
        [DispId(5)] void OnExport([MarshalAs(UnmanagedType.IDispatch)] object control);
        [DispId(6)] void OnRestore([MarshalAs(UnmanagedType.IDispatch)] object control);
        [DispId(8)] void OnCreateBranch([MarshalAs(UnmanagedType.IDispatch)] object control);
        [DispId(9)] void OnSwitchBranch([MarshalAs(UnmanagedType.IDispatch)] object control);
        [DispId(10)] void OnMergeBranch([MarshalAs(UnmanagedType.IDispatch)] object control);
        [DispId(11)] void OnDeleteBranch([MarshalAs(UnmanagedType.IDispatch)] object control);
        [DispId(13)] void OnAbout([MarshalAs(UnmanagedType.IDispatch)] object control);
        [DispId(15)] void OnImportReview([MarshalAs(UnmanagedType.IDispatch)] object control);
        [DispId(16)] void OnLinkRemote([MarshalAs(UnmanagedType.IDispatch)] object control);
        [DispId(17)] void OnCloneRemote([MarshalAs(UnmanagedType.IDispatch)] object control);
        [DispId(18)] void OnFetchRemote([MarshalAs(UnmanagedType.IDispatch)] object control);
        [DispId(19)] void OnPullRemote([MarshalAs(UnmanagedType.IDispatch)] object control);
        [DispId(20)] void OnPushRemote([MarshalAs(UnmanagedType.IDispatch)] object control);
        [DispId(22)] void OnProject([MarshalAs(UnmanagedType.IDispatch)] object control);
        [DispId(23)] void OnWorkspace([MarshalAs(UnmanagedType.IDispatch)] object control);
        [DispId(24)] bool OnWordGitTabShown([MarshalAs(UnmanagedType.IDispatch)] object control);
        [DispId(25)] [return: MarshalAs(UnmanagedType.IDispatch)] object GetImage([MarshalAs(UnmanagedType.IDispatch)] object control);
        [DispId(26)] void OnSettings([MarshalAs(UnmanagedType.IDispatch)] object control);
        [DispId(27)] void OnRibbonLoad([MarshalAs(UnmanagedType.IDispatch)] object ribbon);
        [DispId(28)] [return: MarshalAs(UnmanagedType.BStr)] string GetLabel([MarshalAs(UnmanagedType.IDispatch)] object control);
        [DispId(29)] [return: MarshalAs(UnmanagedType.BStr)] string GetSupertip([MarshalAs(UnmanagedType.IDispatch)] object control);
    }

    // The COM entry point Word loads. It only wires Word's callbacks to the workflows; the state
    // they share lives in AddInContext:
    //   RibbonView        Ribbon markup and tab callbacks
    //   HistoryPaneHost   the history pane of each window and the actions it sends back
    //   VersionWorkflow   commit, version picker, preview / compare / export / restore, branches
    //   MergeCoordinator  branch, version, collaboration and returned-draft merges
    //   RemoteWorkflow    link / clone / fetch / pull / push and projects
    [ComVisible(true), Guid("C5707F76-F46F-4A11-800B-18E7D98377D3"), ProgId("WordGit.Connect")]
    [ClassInterface(ClassInterfaceType.None), ComDefaultInterface(typeof(IWordGitActions))]
    public sealed class Connect : IDTExtensibility2, IRibbonExtensibility, IWordGitActions, ICustomTaskPaneConsumer
    {
        private readonly AddInContext context = new AddInContext();
        private readonly RibbonView ribbon;
        private readonly MergeCoordinator merges;
        private readonly VersionWorkflow versions;
        private readonly RemoteWorkflow remotes;
        private readonly HistoryPaneHost historyPanes;
        private StartupPaneOpener startupPanes;

        public Connect()
        {
            ribbon = new RibbonView(context);
            context.UseRibbonInvalidator(ribbon.Invalidate);
            merges = new MergeCoordinator(context);
            versions = new VersionWorkflow(context, merges);
            SettingsDialog.Host = versions;
            remotes = new RemoteWorkflow(context, merges);
            historyPanes = new HistoryPaneHost(context, versions, remotes);
            context.UsePaneShower(historyPanes.Show);
        }

        internal AddInContext Context { get { return context; } }
        internal MergeCoordinator Merges { get { return merges; } }

        public void OnConnection(object app, int mode, object instance, ref Array custom)
        {
            try { Application.SetCompatibleTextRenderingDefault(false); }
            catch (InvalidOperationException) { }
            UiThread.EnsureContext();
            context.App = app;
            context.Word = new WordDocuments(app);
            AppPaths.CleanSessions(1);
            SharedSettings.LoadThemeFromDisk();
            context.StartKernel();
            context.Updates = new UpdateCoordinator(() => context.Word != null, () => context.Operations.Count != 0, () => context.Word.Owner);
            context.Workspace = new WorkspaceController(app, context.Word, () => context.Panes, context.Operations,
                action => context.Guard(action), historyPanes.Show, remotes.ShowProjectForFolder);
            context.Workspace.Attach();
            startupPanes = new StartupPaneOpener(app, () => context.Panes, () => context.Workspace,
                (window, deferReveal) => historyPanes.Show(window, null, true, deferReveal));
            startupPanes.AttachEarly();
        }

        public void CTPFactoryAvailable(ICTPFactory factory)
        {
            context.Panes = new TaskPanes(factory);
            if (startupPanes != null) startupPanes.NotifyReady();
        }

        public void OnDisconnection(int mode, ref Array custom)
        {
            if (startupPanes != null) { startupPanes.Dispose(); startupPanes = null; }
            if (context.Updates != null) { context.Updates.Dispose(); context.Updates = null; }
            if (context.Workspace != null) { context.Workspace.Detach(); context.Workspace = null; }
            if (context.Panes != null) context.Panes.Dispose();
            context.Panes = null;
            if (context.App != null) WordDocuments.Release((object)context.App);
            context.App = null;
            context.Word = null;
            UiThread.Shutdown();
        }
        public void OnAddInsUpdate(ref Array custom) { }
        public void OnStartupComplete(ref Array custom)
        {
            context.ShowStartupNotices();
            if (startupPanes != null) startupPanes.Begin();
        }

        // Word cannot be stopped from quitting here, but it waits while this call pumps messages,
        // so a commit or push that the user left running in the background is not cut off.
        public void OnBeginShutdown(ref Array custom)
        {
            UiThread.EnsureContext();
            if (startupPanes != null) startupPanes.Stop();
            if (context.Updates != null) context.Updates.Stop();
            if (context.Workspace != null) context.Workspace.Stop();
            try { context.Operations.WaitForCompletion(); }
            catch (Exception error) { AppPaths.LogError("shutdown wait: " + error); }
        }

        public string GetCustomUI(string ribbonId) { return ribbon.GetCustomUI(ribbonId); }
        public void OnRibbonLoad(object ribbonObj) { ribbon.OnLoad(ribbonObj); }
        public string GetLabel(object control) { return ribbon.GetLabel(control); }
        public string GetSupertip(object control) { return ribbon.GetSupertip(control); }
        public bool OnWordGitTabShown(object control) { return ribbon.TabShown(); }
        public object GetImage(object control) { return ribbon.GetImage(control); }

        public void OnCommit(object control) { context.Guard(versions.CommitCurrent); }
        public void OnHistory(object control)
        {
            if (context.Panes == null) { versions.OpenHistory(null); return; }
            context.Guard(historyPanes.ToggleActive);
        }
        public void OnPreview(object control) { versions.OpenHistory(HistoryAction.Preview); }
        public void OnCompare(object control) { versions.OpenHistory(HistoryAction.Compare); }
        public void OnExport(object control) { versions.OpenHistory(HistoryAction.Export); }
        public void OnRestore(object control) { versions.OpenHistory(HistoryAction.Restore); }
        public void OnCreateBranch(object control) { versions.OpenHistory(HistoryAction.CreateBranch); }
        public void OnSwitchBranch(object control) { versions.OpenHistory(HistoryAction.SwitchBranch); }
        public void OnMergeBranch(object control) { versions.OpenHistory(HistoryAction.MergeBranch); }
        public void OnDeleteBranch(object control) { versions.OpenHistory(HistoryAction.DeleteBranch); }
        public void OnImportReview(object control) { versions.OpenHistory(HistoryAction.ImportReview); }

        public void OnAbout(object control) { context.Guard(() => versions.ShowSettings(SettingsPage.About)); }
        public void OnSettings(object control) { context.Guard(() => versions.ShowSettings(SettingsPage.General)); }

        public void OnLinkRemote(object control) { context.Guard(remotes.LinkRemote); }
        public void OnCloneRemote(object control) { context.Guard(remotes.CloneRemote); }
        public void OnProject(object control) { context.Guard(remotes.ShowProject); }
        public void OnWorkspace(object control) { context.Guard(() => { if (context.Workspace != null) context.Workspace.ToggleDefault(); }); }
        public void OnFetchRemote(object control) { context.Guard(() => remotes.SyncRemote(RemoteSync.Fetch)); }
        public void OnPullRemote(object control) { context.Guard(() => remotes.SyncRemote(RemoteSync.Pull)); }
        public void OnPushRemote(object control) { context.Guard(() => remotes.SyncRemote(RemoteSync.Push)); }
    }
}

namespace WordGit
{
    // The WordGit Ribbon tab: the markup Word asks for and the callbacks that decide how the tab
    // is drawn. Button actions are routed by Connect to the workflows.
    internal sealed class RibbonView
    {
        private readonly AddInContext context;

        internal RibbonView(AddInContext context) { this.context = context; }

        internal static string Markup() { return RibbonDefinition.Markup(); }

        internal string GetCustomUI(string ribbonId) { return Markup(); }

        internal object GetImage(object control)
        {
            if (control == null) return RibbonIcons.PictureFor("about", true, PaneTheme.Current().IsDark);
            var ribbonControl = control as IRibbonControl;
            var id = ribbonControl != null ? ribbonControl.Id : (control as string ?? (string)((dynamic)control).Id);
            return RibbonIcons.PictureForButton(id);
        }

        // getEnabled of the About button: Word asks when the tab first renders, which is when the
        // background update reminder may start. The button itself stays enabled.
        internal bool TabShown()
        {
            if (context.Updates != null) context.Updates.Request();
            return true;
        }
    }
}

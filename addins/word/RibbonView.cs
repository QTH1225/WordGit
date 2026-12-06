using System;
using System.Runtime.InteropServices;

namespace WordGit
{
    // The WordGit Ribbon tab: the markup Word asks for and the dynamic callbacks (GetLabel,
    // GetSupertip, GetImage) that allow live language and theme switching via IRibbonUI.Invalidate().
    internal sealed class RibbonView
    {
        private readonly AddInContext context;
        private IRibbonUI ribbonUI;

        internal RibbonView(AddInContext context) { this.context = context; }

        internal static string Markup() { return RibbonDefinition.Markup(); }

        internal string GetCustomUI(string ribbonId) { return Markup(); }

        internal void OnLoad(object ribbon)
        {
            ribbonUI = ribbon as IRibbonUI;
        }

        internal void Invalidate()
        {
            var ui = ribbonUI;
            if (ui == null) return;
            try { ui.Invalidate(); }
            catch (COMException) { }
            catch (InvalidComObjectException) { }
        }

        private static string ControlId(object control)
        {
            if (control == null) return null;
            var ribbonControl = control as IRibbonControl;
            if (ribbonControl != null) return ribbonControl.Id;
            var literal = control as string;
            if (literal != null) return literal;
            return (string)((dynamic)control).Id;
        }

        internal string GetLabel(object control)
        {
            return RibbonMarkup.LabelOf(ControlId(control));
        }

        internal string GetSupertip(object control)
        {
            return RibbonMarkup.SupertipOf(ControlId(control));
        }

        internal object GetImage(object control)
        {
            if (control == null) return RibbonIcons.PictureFor("about", true, PaneTheme.Current().IsDark);
            return RibbonIcons.PictureForButton(ControlId(control));
        }

        // getEnabled of the Settings button: Word asks when the tab first renders, which is when the
        // background update reminder may start. The button itself stays enabled.
        internal bool TabShown()
        {
            if (context.Updates != null) context.Updates.Request();
            return true;
        }
    }
}

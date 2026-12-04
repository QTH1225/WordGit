namespace WordGit
{
    // Word ribbon XML with unified custom vector & brand icons (getImage="GetImage"). The markup is
    // generated from ui/ribbon.json (scripts/generate-ui.js -> RibbonMarkup.g.cs), the same source
    // as WPS's addin-wps/ribbon.xml.
    internal static class RibbonDefinition
    {
        internal static string Markup()
        {
            return RibbonMarkup.Xml.Replace("{WordGitVersion}", AppInfo.DisplayVersion);
        }
    }
}

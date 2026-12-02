namespace PlayGif.Common
{
    public static class Constants
    {
        #region Plugin Info

        public const string PluginName = "PlayGif";
        public const string MenuSectionName = "PlayGif";
        public const string CustomElementSource = "PlayGif";
        public const string CustomElementName = "AnimatedDescription";

        #endregion

        #region WebView2

        public const string VirtualHostName = "playgif.local";
        public const string ShellPageResource = "PlayGif.Resources.shell.html";
        public const string EditorPageResource = "PlayGif.Resources.editor.html";
        public const int MaxRendererRebuilds = 3; // per session, after its browser process dies

        #endregion

        #region Cache

        public const string GamesCacheFolder = "Games";
        public const int DefaultMaxCachePerGameMB = 100;

        #endregion

        #region File Extensions

        public static readonly string[] SupportedMediaExtensions =
            { ".gif", ".webp", ".apng", ".avif", ".webm", ".mp4" };

        #endregion

        #region Visual Tree

        public const string HtmlDescriptionPartName = "PART_HtmlDescription";
        // Inside DescriptionHost, the slot a theme places with CustomElementName
        public const string HostSlotName = "PlayGif_RendererSlot";
        public const string DescriptionPanelPartName = "PART_ElemDescription";
        public const string FullscreenScrollPartName = "PART_ScrollHtmlDescription";
        // Some themes use non-standard names
        public static readonly string[] AlternateDescriptionNames =
            { "DescriptionText", "PART_Description" };
        // Playnite's description control, shared by Desktop and Fullscreen
        public const string HtmlTextViewTypeName = "Playnite.Controls.HtmlTextView, Playnite";

        // After the description appears it stays hidden until it holds still this
        // many frames, waiting at most the second figure for a theme's entrance
        public const int SettleStillFrames = 3;
        public const int SettleMaxFrames = 120;

        public const string ProjectUrl = "https://github.com/aHuddini/PlayGif";
        public const string IssuesUrl = "https://github.com/aHuddini/PlayGif/issues";

        // Video scale choices, shared by the settings dropdown and the per-game
        // menu so the two can't drift apart. The shell clamps to 10-100.
        public static readonly int[] VideoScaleSteps = { 100, 90, 75, 50, 35, 25 };


        #endregion
    }
}

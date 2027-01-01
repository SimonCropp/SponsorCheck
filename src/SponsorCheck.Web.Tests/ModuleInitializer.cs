static class ModuleInitializer
{
    [ModuleInitializer]
    public static void Init()
    {
        VerifierSettings.AddExtraSettings(_ => _.OmitTrailingIndentSpace = true);
        VerifyPlaywright.Initialize();
        VerifierSettings.InitializePlugins();
        VerifierSettings.Inline(maxLines: 10, applyMaxLinesToExisting: true);

        // Blazor emits <!--!--> markers around every rendered region, which outnumber the real markup and
        // carry no information. Verify runs this kind of scrubber before the pretty print, which would
        // otherwise read the one in the title as text, since a title cannot hold a comment.
        VerifierSettings.ScrubReplace("html", "<!--!-->", "");

        // Playwright hands back the page markup as one long line, which makes a snapshot diff
        // unreadable and hides where a change actually landed. AngleSharp re-serializes it as an
        // indented tree, so a diff points at the element that moved.
        HtmlPrettyPrint.All(nodes =>
        {
            ScrubCaretHiding(nodes);
            ScrubBuildOutput(nodes);
        });

        // The wizard bundles its own fonts (see wwwroot/fonts/readme.md), so layout — and therefore
        // screenshot dimensions — match on every OS. What still differs is rasterization: FreeType
        // and DirectWrite hint and antialias the same outlines differently. SSIM compares structure
        // rather than exact pixels, so a lenient threshold absorbs that while still catching real
        // layout changes.
        VerifierSettings.UseSsimForPng(.7);

        VerifierSettings.ScrubLinesWithReplace(_ =>
            Regex.Replace(
                _,
                "blazor:elementreference=\"[^\"]*\"",
                "blazor:elementreference=\"scrubbed\"",
                RegexOptions.IgnoreCase));

        // The author flow surfaces the current SponsorCheck version (generated from $(Version)) in
        // placeholders; scrub it so html screen snapshots survive version bumps.
        VerifierSettings.ScrubReplace("html", WizardDefaults.SponsorCheckVersion, "{SponsorCheckVersion}");
    }

    static Regex fingerprint = new(@"\.[a-z0-9]{10}(?=(\.lib\.module)?\.js$)");

    /// <summary>
    /// The publish fills index.html's preload links, import map and blazor.webassembly script
    /// (OverrideHtmlAssetPlaceholders) with fingerprinted file names and their hashes, which change with
    /// every build of the app and differ between a Debug and a Release one. The map's entries are sorted
    /// by those names, so even their order varies: its content is pinned whole. boot.js adds a link of its
    /// own for BlazorBoot's module, at the test server's address, whose port is picked per run. The
    /// build's link for the same file stays, and that one is dropped.
    /// </summary>
    static void ScrubBuildOutput(INodeList nodes)
    {
        // materialized since removing a node mutates the tree being walked
        foreach (var link in nodes.QuerySelectorAll("link[rel=modulepreload][href^=http]").ToList())
        {
            link.Remove();
        }

        foreach (var map in nodes.QuerySelectorAll("script[type=importmap]"))
        {
            map.TextContent = map.TextContent.Length == 0 ? "" : "scrubbed";
        }

        foreach (var element in nodes.QuerySelectorAll("link[integrity], script[src]"))
        {
            if (element.HasAttribute("integrity"))
            {
                element.SetAttribute("integrity", "sha256-scrubbed");
            }

            var name = element.LocalName == "link" ? "href" : "src";
            element.SetAttribute(name, fingerprint.Replace(element.GetAttribute(name)!, ".{fingerprint}"));
        }
    }

    static Regex caretHiding = new(@"\s*caret-color\s*:\s*transparent\s*!\s*important\s*;?", RegexOptions.IgnoreCase);

    /// <summary>
    /// Before every screenshot Playwright stamps <c>caret-color: transparent !important</c> as an inline
    /// style on each <c>input</c>/<c>textarea</c>/<c>[contenteditable]</c>, then restores the property
    /// afterwards — which leaves an empty <c>style</c> attribute behind. The restore runs through a
    /// non-stalling evaluate, so it is silently skipped whenever the page's main thread is busy (routine
    /// with the WASM runtime), and the markup captured for the html target ends up with either form
    /// depending on machine speed. Neither belongs in the snapshot: normalize both away.
    /// </summary>
    static void ScrubCaretHiding(INodeList nodes)
    {
        foreach (var element in nodes.DescendantsAndSelf<IElement>())
        {
            var style = element.GetAttribute("style");
            if (style == null)
            {
                continue;
            }

            var scrubbed = caretHiding.Replace(style, "");
            if (scrubbed.Trim().Length == 0)
            {
                element.RemoveAttribute("style");
            }
            else if (scrubbed != style)
            {
                element.SetAttribute("style", scrubbed);
            }
        }
    }
}

# TextMate themes and syntax highlighting

OpenDevelop uses TextMate grammars and themes for fast lexical syntax highlighting. A grammar
recognizes constructs such as tags, strings, comments and Razor directives; a theme assigns colors
and font styles to those constructs.

## Select a theme

1. Open **Tools > Options**.
2. Open the **Fonts and Colors** or **Text Editor Appearance** page.
3. Choose a built-in color theme and apply it.
4. Reopen an editor tab if an already-open document does not repaint immediately.

The exact page name can vary with the platform UI. Theme changes affect editor colors, not language
semantics.

## Razor and web files

The syntax mode is selected from the file extension. Typical modes are:

- `.razor` and `.cshtml`: Razor grammar with HTML and embedded C# regions.
- `.html` and `.htm`: HTML grammar.
- `.css`, `.scss` and `.less`: CSS-family grammars.
- `.js` and `.ts`: JavaScript/TypeScript grammars.

If a file is highlighted as plain text, verify its extension and reopen it. A manually selected
syntax mode may override automatic detection until the document is reopened.

## Syntax highlighting versus IntelliSense

TextMate is responsible for lexical colors and styles. Roslyn, Razor Language Server and HTML
Language Server provide completion, Hover, diagnostics, formatting and navigation. Changing a
TextMate theme does not enable or disable those language features.

For Razor files, HTML coloring can still work when the external HTML Language Server is missing;
only delegated HTML semantic features are unavailable. See
[`html-language-server.md`](html-language-server.md) for installation instructions.

## Custom themes and grammars

Custom theme and grammar formats are implementation-dependent and may change between releases.
Keep personal copies outside the installation directory so an OpenDevelop update does not overwrite
them. After adding a custom resource, restart OpenDevelop or reload the language/theme resources if
that command is available in the current release.

If a custom theme makes text unreadable, switch back to a built-in theme. If a custom grammar
causes incorrect coloring, disable it and verify the file extension before reporting a language
service problem.

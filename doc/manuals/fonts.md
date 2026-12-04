# Fonts

OpenDevelop uses separate settings for the application interface and the code editor. Changing
the editor font does not change menus, tool windows or dialogs.

## Change the editor font

1. Open **Tools > Options**.
2. Select the editor font/appearance settings page provided by your OpenDevelop build.
3. Select the **Text Editor** category.
4. Choose a font family and size, then apply the change.
5. Open an editor tab to verify the result.

Choose a monospaced font for source code. OpenDevelop preserves the selected family, size and
style in user settings; it does not install fonts for you.

## Install a font supplied by someone else

Install the font in the operating system first, then restart OpenDevelop if it does not appear in
the font list. On macOS, open the `.ttf` or `.otf` file with Font Book. On Windows, use **Install**
from the font file's context menu. On Linux, copy the font to a user font directory and refresh the
font cache according to the distribution's instructions.

## CJK and emoji text

Source files may contain characters not covered by the selected font. The operating system then
uses a fallback font. For Chinese, Japanese and Korean source, select a family with the required
glyph coverage or install an appropriate CJK font. Emoji rendering depends on the operating system
and may use a different fallback font.

## Troubleshooting

- If a font is missing from the list, confirm that the operating system recognizes it and restart
  OpenDevelop.
- If text is not aligned in columns, switch to a monospaced family.
- If text looks blurry, check the operating-system display scale and OpenDevelop's UI scale before
  increasing the font size.
- To restore the default, select the default editor font in the same Options page and apply it.

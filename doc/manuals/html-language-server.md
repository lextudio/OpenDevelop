# Installing HTML IntelliSense dependencies

OpenDevelop's HTML add-in always provides syntax highlighting and file opening. HTML completion,
hover, diagnostics, formatting and outline require two user-installed components:

1. Node.js (the runtime used by the language server).
2. The open-source `vscode-langservers-extracted` npm package.

OpenDevelop detects these components when the HTML add-in starts. It never installs packages or
changes the user's Node environment automatically. If the components are missing, the add-in logs
the missing dependency and keeps basic HTML editing available.

When the add-in reports a missing dependency, check the IDE log for the detected availability state
and use this manual to install the dependency. Restart OpenDevelop
after installing Node or the npm package so the add-in performs detection again.

## Install

Install Node.js using the official installer, your operating system package manager, or `nvm`.
Then install the language server globally:

```sh
npm install --global vscode-langservers-extracted
```

Verify both commands from a terminal:

```sh
node --version
vscode-html-language-server --stdio
```

The server command waits for LSP input; stop it with Ctrl+C after confirming it starts.

## IDE environments and custom paths

GUI applications may not inherit the same `PATH` as an interactive shell. With `nvm`, start
OpenDevelop from a shell where the desired Node version is selected. For development and test runs,
the probe also accepts an explicit server path:

```sh
export OD_HTML_LSP_BIN=/absolute/path/to/vscode-html-language-server
```

On Windows test runs, use the full path to `vscode-html-language-server.cmd` for `OD_HTML_LSP_BIN`.

## Diagnostics

The HTML add-in reports one of these states:

- `Available`: Node and the language-server executable were found.
- `NodeMissing`: install Node.js and restart OpenDevelop.
- `LanguageServerMissing`: install `vscode-langservers-extracted`, or set `OD_HTML_LSP_BIN`.

Razor files continue to receive Razor/C# language features when HTML support
is unavailable; only delegated HTML semantics are disabled.

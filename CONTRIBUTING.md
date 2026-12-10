# Contributing to OpenDevelop

Thanks for helping to improve OpenDevelop.

## Where to start

- **Small fix** (a bug, a typo, a missing translation): open a pull request directly.
- **Larger change** (a new feature, a refactoring, a new dependency): open an
  [issue](https://github.com/lextudio/OpenDevelop/issues/new/choose) first, so that we can agree on the approach before
  you spend time on it. [It may fit better as an add-in](#where-does-your-change-belong).
- **Question or idea:** open an issue as well. All discussions happen in Issues; there is no separate discussion board.

Use one issue per topic, so that each can be tracked and closed on its own.

## Where help is needed

Look for issues labeled
[good first issue](https://github.com/lextudio/OpenDevelop/issues?q=is%3Aopen+label%3A%22good+first+issue%22) or
[help wanted](https://github.com/lextudio/OpenDevelop/issues?q=is%3Aopen+label%3A%22help+wanted%22), and leave a comment
before you start on one. These areas always need help:

- **Everyday use on Windows and Linux.** Open your own projects and report what breaks, with steps to reproduce it.
- **Translations.** The texts are in `data/resources/StringResources.<language>.resx`; `StringResources.resx` is the
  English original.
- **Documentation.** Correct whatever did not match what you saw, starting with the build instructions.
- **The UI framework below the IDE.** Many problems with windows, text, input and rendering are fixed in LibreWPF,
  LibreWinForms or ProGPU; see [Fixes in the UI framework](#fixes-in-the-ui-framework).

## Where does your change belong?

There are three places to contribute to, and they differ in who maintains the code, who decides on releases, and how
users get it. Decide this before you write a new feature.

| | This repository | [opendevelop-addins](https://github.com/lextudio/opendevelop-addins) | Your own repository |
|---|---|---|---|
| **Meant for** | The IDE itself: what almost every user needs, and what add-ins build on | Optional features that the project is willing to maintain | Everything else: niche, experimental or commercial features, or a product of your own |
| **Who decides** | Maintainers, by pull request | Maintainers, by pull request | You |
| **Who maintains it** | Maintainers, with your help | Maintainers, with your help | You |
| **How users get it** | Part of every OpenDevelop download | From the AddIn Manager; the repository is trusted by default from 6.0.0 | From the AddIn Manager, after they add your repository to their trusted list |
| **Released** | With OpenDevelop | Together with the other add-ins there, under one version | Whenever you like, under your own version |
| **License** | MIT | MIT only | Your choice |

### This repository: change the IDE

Choose it for bug fixes, editor, project system, build and debugging work, and for extension points that an add-in is
missing.

- **For:** every user gets your change without installing anything. You can change any part of the IDE, and its tests
  guard your code against later changes.
- **Against:** the bar is the highest. The change has to work on Windows, macOS and Linux, adds to the size and upkeep
  of every installation, and waits for review and for the next OpenDevelop release.

### opendevelop-addins: share an optional feature

Choose it for improvements to the add-ins that already live there, and for a new add-in that many users would want but
not everyone needs. Only add-ins under the MIT License are accepted. Propose a new add-in in an
[issue there](https://github.com/lextudio/opendevelop-addins/issues/new/choose) before you open a pull request.
Accepting one means maintaining it, so approval is not guaranteed, even for an add-in that works well. See
[its contribution guide](https://github.com/lextudio/opendevelop-addins/blob/master/CONTRIBUTING.md) for the details.

- **For:** users find the add-in without having to trust another publisher. Packaging and releasing are already set up,
  and the maintainers move the add-in along when the extension API changes.
- **Against:** your proposal may be declined, and changes need review. You cannot release on your own: all add-ins there
  share one version and one release. An add-in is built against a published OpenDevelop, so it can only use what that
  version offers.

### Your own repository: stay independent

Choose it to move fast, to try out an idea, or to keep control of the code, the license and the releases. You need no
pull request and no permission from us.

- **For:** you decide on everything, and can publish as soon as it works: attach an `.odaddin` file to a GitHub release
  of a public repository.
- **Against:** you do everything, too. You build, test and support it, and publish a new version when a new OpenDevelop
  version needs one. Users have to learn about your repository and choose to trust it, because an add-in runs with their
  full rights.

### Not sure?

- If it can be built as an add-in, start in your own repository. A proven add-in can be proposed for
  opendevelop-addins later, if it is under the MIT License.
- If only a missing extension point stops you, propose that extension point here and keep the feature in your add-in.
- If it fixes or improves something the IDE already does, it belongs here.
- If a small WPF or Windows Forms application without any OpenDevelop code shows the same problem, it belongs in the
  [UI framework](#fixes-in-the-ui-framework).

To get started with an add-in, read the guides, samples and API reference in
[lextudio/opendevelop-extensibility](https://github.com/lextudio/opendevelop-extensibility). They describe
`OpenDevelop.Extensibility`, which is available from OpenDevelop 6.0.0. The same version deprecates the AddIn-tree API
inherited from SharpDevelop, so do not base new add-ins on it.

## Fixes in the UI framework

OpenDevelop runs on LibreWPF and LibreWinForms, which draw through ProGPU. It gets all three from
[OpenAvalon](https://github.com/lextudio/openavalon), a distribution that combines them, adds some changes of its own and
publishes matching packages.

**Send your change to the upstream project whenever you can.** Every user of that project then benefits, and OpenAvalon
gets the change when it takes over a newer upstream version. Only a problem that is specific to OpenAvalon belongs there.

| The problem is in | Contribute to |
|---|---|
| WPF: controls, layout, text, XAML, windows | [wieslawsoltes/LibreWPF](https://github.com/wieslawsoltes/LibreWPF) |
| Windows Forms, also when hosted in WPF | [wieslawsoltes/LibreWinForms](https://github.com/wieslawsoltes/LibreWinForms) |
| Rendering, the graphics backends and the native window layer | [wieslawsoltes/ProGPU](https://github.com/wieslawsoltes/ProGPU) |
| OpenAvalon only: its packages and versions, features that upstream does not have, such as the XAML source generator, or a bug caused by its own changes | [lextudio/openavalon](https://github.com/lextudio/openavalon) |

1. Reproduce the problem in a small application without OpenDevelop.
2. Check whether the upstream source has the same problem. If it does, report or fix it upstream. If it does not, report it to
   OpenAvalon.
3. Base an upstream pull request on the upstream branch, not on the `openavalon` branch of our forks, and follow the
   contribution guide of that project. Its maintainers decide whether to accept the change.

If you cannot tell where a problem comes from, open an issue here, and we will help you to find out. If OpenDevelop needs a
fix before upstream has accepted it, mention the upstream issue or pull request here, so that we can consider carrying the
fix in OpenAvalon for the time being.

## Building from source

Follow [Build from source](doc/technotes/build-from-source.md). On a fresh clone, run
`pwsh ./sync-openavalon-feed.ps1` before anything else restores packages, including Visual Studio. Otherwise the restore
fails with `401 (Unauthorized)` from `nuget.pkg.github.com/lextudio`. The script needs a GitHub credential with the
`read:packages` scope.

## Pull requests

- Keep each pull request to one change, and leave unrelated reformatting out. Follow [.editorconfig](.editorconfig);
  the code is indented with tabs.
- Explain what changes for the user and why, and link the issue if there is one.
- Run the tests that cover your change, add one where it is practical, and list the commands and results in the
  description. Most unit tests are in `tests/OpenDevelop.Base.Tests`:

  ```bash
  dotnet test --project tests/OpenDevelop.Base.Tests/OpenDevelop.Base.Tests.csproj -c Debug
  ```

  You do not need to run the full integration suite. To run a single integration test, follow
  [its guide](tests/OpenDevelop.IntegrationTests/TESTING.md).
- Mention what you could not test, such as a platform you do not have.
- AI tools are welcome. Say that you used one, and submit only code that you understand and have tested yourself.

[AGENTS.md](AGENTS.md) contains working rules for the maintainers' coding agents. Its review and commit procedure
(OpenCode) is the maintainers' job; contributors do not need to run it.

## License

By submitting a pull request to this repository, you confirm that you have the right to contribute its content and agree
to license it under the [MIT License](LICENSE). No separate agreement is needed. If you include code or assets from
another project, name the source and its license in the pull request.

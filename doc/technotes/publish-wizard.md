# Publish wizard

Status: 2026-12-28. The wizard is the add-in `src/AddIns/Misc/Publishing`, with .msix, .deb, Android and the browser; macOS comes from the debugger add-in. The contract is `ProjectPublishing.cs` in the base library, not frozen. Checked so far: the macOS formats with a real project, without a certificate.

## Rule: MSBuild does the work, the wizard only fills it in

Everything the wizard does is one `dotnet publish` with properties. It shows that command on its last page, so the same
result can be had on the command line and in CI, and nobody depends on the IDE's defaults. The project templates do not change:
the wizard reads what a project has and asks for what is missing.

- About the application (`ApplicationId`, `ApplicationTitle`, `ApplicationDisplayVersion`, `ApplicationVersion`, icon, minimum system):
  written to the project file when the user changes it.
- About this user (team, certificate, last choices, output folder): in the user's own settings of the project, never in the project file.
- Secrets: in the keychain only.

## Choices

| Question | Answers |
|---|---|
| Where to? | Own distribution; Mac App Store (always signed, always `.pkg`) |
| Result | `.app` (also as `.zip` if wanted), `.dmg` |
| Signature | none, that is ad hoc, which Apple silicon needs (without the hardened runtime: .NET would refuse its own libraries); Developer ID, notarized |
| Processor | Apple silicon, Intel |

Default: with a paid team `.dmg` and notarized, without one `.app` and ad hoc.

A notarized `.app` goes to Apple as a zip made with `ditto`; the ticket is stapled to the `.app`, and a zip for users is made after that.
A zip made in another way loses the signatures of files that are no programs (they are extended attributes).

## Who makes the `.app`

| Project | How |
|---|---|
| Uno.Sdk | `-p:PackageFormat=app` (since Uno 6.1) |
| OpenAvalon.Sdk with `SupportsMacOSAppBundle=true` | the same property |
| older OpenAvalon.Sdk | the IDE puts the self-contained publish folder into `Contents/MacOS` |

The property names that both SDKs know are Uno's: `PackageFormat`, `CodesignKey`. Names of OpenAvalon.Sdk's own begin with `MacOS`.

## How users change what they get

1. Files in the project, found by name, no setting needed: `Platforms/macOS/Info.plist` (its keys win over the generated ones),
   `Platforms/macOS/Entitlements.plist`, `Platforms/macOS/AppIcon.icns`. For Uno the wizard passes them as `UnoMacOSCustomInfoPlist` and `UnoMacOSEntitlements`.
2. Properties for other places of these files (`MacOSInfoPlist`, `MacOSEntitlements`, `MacOSAppIcon`), and items for additional
   content: `<MacOSBundleFile Include="..." BundlePath="Contents/Resources/..." />`.
3. Targets: `AfterMacOSAppBundle` runs when the bundle is complete and before it is signed, with `$(AppBundlePath)`. A project hooks in with `AfterTargets`.
4. The disk image: a script of the user's own instead of ours, named by `MacOSDiskImageScript` in the project. It gets the signed `.app` and
   the path of the image; signing and notarizing the image stay with the wizard. For a background and an icon layout.
5. Add-ins for other frameworks and destinations, see "Add-ins".

"Customize" on the result page creates the files of point 1 with the generated values and opens them.

## Add-ins

One add-in owns what all have in common: the entry "Publish..." of the project, the pages, running `dotnet publish`, the output, the remembered
choices. Passwords are only in the store for secrets of the system. Everything about a framework comes from a provider:

| A provider says | Example |
|---|---|
| which projects it serves | the project's evaluated properties, such as `SupportsMacOSAppBundle` |
| its formats | `.app`, `.dmg`, `.msix`, `.deb`, `.apk`, `.aab`, web folder; and on which system each can be made |
| the fields of a format | name, kind (text, choice, file, secret), check, whether the value belongs to the project or to the user |
| the properties for `dotnet publish` | `-p:PackageFormat=msix` |
| steps after it, if any | notarize, make the disk image |

A provider draws no pages; the wizard makes them from the fields, so all look alike and work with every theme and language.
OpenAvalon's provider is the first and lives by the same contract. MAUI and ASP.NET Core could follow.

The contract is internal at first. It becomes public in the version of OpenDevelop.Extensibility after 1.1, once two providers and several
formats use it: what is public cannot be changed any more.

## Keys and certificates

What signs belongs to the user, not to the project. Options has a page for each kind; the wizard only chooses one, with a button to add another.
The choice is kept in the user's settings of the project.

| Page | Holds | Where the secret is |
|---|---|---|
| iOS Signing | teams with a key of App Store Connect, teams of Xcode | store for secrets of the system; certificates in the keychain |
| Android Signing | alias, place and expiry of keys, new ones or from a file | passwords in the store for secrets, or asked each time |
| Windows Signing | the certificates for code signing of the user's Windows store; one for tests can be made | Windows; those for tests in a .pfx in the settings folder, their random password in the store for secrets. Not in the store of Windows: the software of signing tokens takes new keys there over and then asks for the PIN |

`AndroidKeyStore` makes and reads PKCS #12 without Java, and reads the older JKS. The IDE never writes over a key file, and never makes Windows
trust a certificate: that step is the user's. Checked with keytool of Java 11 and 25, and with `apksigner` on a published app; a Java 8 did not
open our files.

## Formats of OpenAvalon.Sdk

| Format | Command | Made on |
|---|---|---|
| macOS | `-r osx-arm64 -p:PackageFormat=app`; the wizard makes `.dmg` and notarizes | macOS |
| Windows | `-r win-x64 -p:PackageFormat=msix` | Windows |
| Linux | `-r linux-x64 -p:PackageFormat=deb` | Linux, macOS |
| Android | `-f net10.0-android -p:AndroidPackageFormat=aab`, `AndroidSigning*`; passwords as `env:NAME`, never on the shown command line | all |
| Browser | `-f net10.0-browser`, the `wwwroot` folder | all |

`SupportsMacOSAppBundle`, `SupportsMsixPackage` and `SupportsDebPackage` say what the project's SDK can do.
`PublishedPackagePath` is the path of the result for the first three; it is read with the arguments of the publish, `-p:Configuration=Release` included.
Android and the browser are the .NET workloads' own and do not have it.

## Order

1. The add-in with the internal contract; the macOS part moves into it as OpenAvalon's provider.
2. Windows, Linux, Android, browser, one after another as the SDK has them.
3. Both processors in one macOS bundle. Mac App Store, tried with a small sandboxed program. iPhone and iPad.
4. The public contract.

Uno.Sdk makes its own packages with the package Uno.Sdk.Extras, which is under a proprietary licence: a project may restore it, we never ship or copy it.

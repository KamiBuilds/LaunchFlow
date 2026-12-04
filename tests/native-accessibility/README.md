# Native MainTabs accessibility regression

This credential-free Windows .NET 8 test extracts **the actual MainTabs template
and item-container style** from the supplied production `MainWindow.xaml`. It
loads the actual `App.xaml` Application.Resources as a ResourceDictionary first
(without constructing LaunchFlow.App or running startup), plus the production
FieldLabel and nested SettingsTabs styles. It
creates a small populated website/settings window, never LaunchFlow or a vault.
There is no hardcoded replacement template.

Build and run on an interactive Windows test desktop with the .NET 8 SDK and
Windows Desktop runtime:

```powershell
dotnet build tests/native-accessibility/MainTabsAccessibility.csproj -c Release
dotnet tests/native-accessibility/bin/Release/net8.0-windows/MainTabsAccessibility.dll LaunchFlow/UI/Shell/MainWindow.xaml LaunchFlow/App.xaml C:/Tests/MainTabs-new-result
```

The result directory must not exist. Paths must be absolute when invoking the
built DLL outside the repository. Run the DLL through `dotnet`, not an apphost.
A Linux cross-build is supported with `-p:EnableWindowsTargeting=true`, but is
**not native execution**. The portable supplemental check is:

```text
python3 tests/native-accessibility/verify_source.py
```

The MTA observer starts one owned STA WPF host in a separate process. Before
reading only that HWND's UIA tree it binds the retained process identity,
creation time, executable path/hash, SID/session, both source-input and fixture hashes,
and window PID/title. It reads peers from both the window and selected tab.
The stage indices are explicitly asserted as 0/1/0/0. A/B/A selection and real
WPF MoveFocus traversal (not OS keyboard injection) must preserve selection, editor
contents, content identity, visible full-width layout, and noninteractive hidden
headers. The transparent zero-height items host must not introduce a visible
header row. WPF may arrange header children beyond its requested zero height;
the test records actual sizes and checks transparency, hit testing and unchanged
content geometry instead of equating requested and arranged sizes.

Typography assertions compare visible FieldLabel/NameBox and nested Settings
controls with the unchanged application and child-style setters, not the current
MainTabs replacement style or its observed values. Inherited FontWeight must
remain SemiBold; explicit FieldLabel foreground and the application TextBox
foreground must retain their own colors. The unbased replacement style is a
negative control: its outer content becomes Normal even while UIA succeeds.

`result.json` includes native CLR/PresentationFramework versions, peer counts,
behavior observations and cleanup. Exit 0 requires all four stages and graceful
host exit; missing peers or harness failures return nonzero. Command and result
publication is atomic. A 90-second host watchdog limits an abandoned test.
Cleanup requests only the owned fixture's exit, waits, and may terminate only
its still identity-verified retained process after failed graceful shutdown;
forced cleanup is never a passing result. No desktop-wide UIA searches, input
injection, tooltips overrides, private application state, passwords or installed
application changes are used.

For sensitivity, run this identical executable against a retained baseline XAML
in a different new result directory. The old headerless template must fail peer
assertions while loaded/visible content and typography observations remain healthy.
Also run the same binary against the unbased repair: UIA must pass but inherited
typography must fail. All cases must use the same unchanged App.xaml. Preserve
that RED result separately from the repaired GREEN. A passing fixture is not
installed LaunchFlow, installer, KeePass or website-login acceptance.

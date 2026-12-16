# Changelog

## 0.3.4 — 2026-12-16

### Bug fixes

- An updated app that was closed within a minute and opened again was replaced by the previous version, unless it calls `MarkHealthy()`. Closing it normally no longer counts as a failed start. A crash, a killed process, an exit code other than 0 and an end within five seconds still do.
- Opening a second instance within that minute rolled the update back under the running first one.
- Installing the next update within that minute could roll it back at once.

## 0.3.3 — 2026-12-16

### Changes

- A rollback no longer calls `UpdateOptions.ExitApplication`; it ends the failed build with `Environment.Exit`. The hook asks a running app to close, but a rollback happens while the app is still starting, so the failed build went on with its startup.
- The restored version is started with `--updated` and `UpdateOptions.RelaunchArguments`, like an updated one, so a single-instance guard that waits after an update waits after a rollback too.
- `Updater.RolledBack` is obsolete and always false: a launch that rolls back ends inside `Updater.Start`.

### Bug fixes

- A build that failed to start was replaced by the previous version, but that version was not started ("Rollback guard failed: Access to the path '….exe.broken' is denied") and the failed build crashed soon after. The rollback now restores and starts the previous version in one go.
- The failed build stayed next to the app as `App.exe.broken`. It is removed at the next healthy start.
- A rollback that cannot put the previous version back leaves the current executable in place instead of none.

## 0.3.2 — 2026-09-24

- Added: both packages are published to nuget.org (`TomLabs.AutoUpdate`, `TomLabs.AutoUpdate.Avalonia`) with icon and README; apps reference them as a `PackageReference` instead of a git submodule. A `v*` tag publishes through nuget.org Trusted Publishing.

## 0.3.1 — 2026-09-24

- Fixed: "updates off: Another instance of the application is running; close it first." stayed for the rest of the session. Whether an update can be applied is now decided again before every check instead of once at startup, so the state clears as soon as the other instance is gone; while that is the only thing in the way, the updater looks again every 30 seconds rather than at the next interval.
- Fixed: a build started by an update reported that message at all — it runs for a moment next to the build it replaced, so the verdict now waits for the first check.
- Fixed: an app that started while another instance was running skipped the rollback guard, so a failed update was never rolled back and the `.exe.old` backup stayed behind.

## 0.3.0 — 2026-09-23

- Changed: the library, the update banner and the tests target .NET 10.
- Fixed: a release published while an app was downloading the previous one failed with "Downloaded file failed the SHA-256 check" and only a restart recovered. Asset urls belong to the channel rather than to a version, so the updater now re-reads the manifest on a checksum mismatch and installs the build that is current; a mismatch on the same version is still reported as a failure.

## 0.2.2 — 2026-09-18

- Changed: the manifest signature is verified only for a build that is newer than the running one, so an older unsigned release no longer reports an error.

## 0.2.2 — 2026-09-17

- Added: `UpdateOptions.AccessToken`, sent as `Authorization: Bearer` with every manifest and download request — what a private app on the TomLabs app store needs (one of the store's download tokens), and enough for GitHub Releases of a private repository.

## 0.2.1 — 2026-09-17

- Fixed: on the nightly channel a build whose commit hash sorted lexically lower than the running one was never offered; nightly now compares the core version and treats any other commit as newer.

## 0.2.0 — 2026-09-15

- Added: optional ECDSA P-256 manifest signatures (`update.json.sig`, `UpdateOptions.PublicKeyPem`, `signing-key` secret of the publish workflow).
- Added: rollback guard — when an updated build does not reach `MarkHealthy()`, the next launch restores the previous executable.
- Changed: `IUpdateSource.FetchAsync` returns `UpdateFetchResult` (manifest + raw bytes + signature).

## 0.1.1 — 2026-09-15

- Fixed: the Avalonia banner showed no text or button in trimmed apps — bindings are now compiled.

## 0.1.0 — 2026-09-15

- Initial release: GitHub Releases and manifest sources, SHA-256 verification, in-place executable swap with
  rollback backup, stable/nightly channels, Avalonia update banner, reusable publish workflow.

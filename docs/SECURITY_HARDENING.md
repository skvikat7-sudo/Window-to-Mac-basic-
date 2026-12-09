# Security hardening and release gates

This branch is experimental and must not be distributed before Windows validation.

## Changes
- Consumer launcher no longer falls back to building source with execution policy bypass.
- New configurations use SafeDesktop, visible taskbar and wallpaper compositing.
- Migration preserves existing shell preferences; configuration reads have a preliminary 1 MiB size check.
- Recovery retains backup if selected native restoration checks fail.
- Installer restricts destination to default per-user folder, rejects detected reparse points and avoids shell-based recursive deletion. Custom install directories are intentionally unsupported on this branch. The running uninstaller can remain on disk.
- Desktop and power glyphs use scalable vector geometry.
- Standalone Rust policy prototype has no runtime integration.

## Blocking release gates
- Compile and execute .NET tests on Windows; test install/uninstall/upgrade in disposable VM.
- Validate custom-directory UI and legacy install migration; ensure uninstall removes only manifest-owned files, never unrelated files. Current directory checks do not eliminate TOCTOU races.
- Verify recovery after forced termination, Explorer restart, multiple monitors and auto-hide transitions. Build an independent watchdog; verify recovery before reporting success.
- Verify opt-in clipboard and notification access on Windows, including disabling access during a read. Review logs and retention.
- Enforce explicit consent for imported configurations that change shell or capture privileges.
- Sign release artifacts and verify publisher identity; publish SBOM and dependency scan results.
- Run the standalone Rust tests with cargo test. Benchmark before integrating.
- Inspect all icons at 100/150/200% DPI; expand consistent geometry to Downloads and remaining controls.
- Measure CPU/GPU/private bytes on reference hardware and run prolonged leak tests.

No security or performance guarantee is implied by this branch.

# Session Recovery rewrite icon

A restored pair of application windows, with the circular restore arrow cut
out of the front pane. This artwork is original to the native rewrite and is
not shared with the legacy Studio or MSI.

- `SessionRecovery.svg` is the editable master.
- `SessionRecovery.ico` contains ten alpha frames from 16 to 256 px. The
  16–128 px entries are 32-bit Windows DIBs with AND masks; 256 px uses PNG.
- From the repository root, regenerate with Inkscape and Python/Pillow:
  `python native/Brand/build-icon.py`. Add `--check` to verify without changing
  the file. The result was generated with Inkscape 1.4.2 and Pillow 13.0.0;
  version differences can affect edge antialiasing.
- Use the same ICO for the rewritten app, setup and uninstall executables.
  Embed it as `ApplicationIcon` and set the runtime window icon wherever the
  app does not automatically show the executable resource.
- Windows acceptance still requires checking the executable in Explorer and the
  running title bar/taskbar at 100% and 250% scaling, with both light and dark
  themes. A valid ICO does not guarantee that a pinned shortcut has refreshed.

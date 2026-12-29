# Licence texts of bundled software

Upstream licence texts that the NuGet packages do not contain, copied unchanged from the source commits of the pinned
versions. `src/Shotgun.App/Notices.targets` puts them together with the texts that are in the packages, as
`THIRD-PARTY-NOTICES.txt`: embedded in `Shotgun.exe` and written next to it by a publish.

| File | From |
| --- | --- |
| `avalonia.txt`, `avalonia-notices.txt` | AvaloniaUI/Avalonia `licence.md` and `NOTICE.md`, 12.1.6 (`cf8e5646`) |
| `microcom.txt` | kekekeks/MicroCom `LICENSE`, 0.11.6 (`76785efc`) |
| `angle-notices.txt` | Third-party code compiled into Avalonia.Angle.Windows.Natives 2.1.27548.20260419 (AvaloniaUI/angle `1c898059`, and the revisions in its `DEPS`) |

When you update Avalonia, compare these with the new version's. The commit is in the package's `.nuspec`. A package
that `Notices.targets` does not know fails the publish.

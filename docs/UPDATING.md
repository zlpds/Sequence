# Publishing an update

Use a three-part version such as `0.2.1` or `0.3.0`. Published tags should never be moved or reused.

1. Set `Version` in `Directory.Build.props` to the new version.
2. Run `Build.cmd` and test `builds/Sequence/Sequence.exe`.
3. Confirm `builds/SequenceSetup.exe` installs and opens correctly when installer behavior changed.
4. Commit the release changes and push `main`.
5. Tag that commit with the release notes, as a bulleted list with at most 8 words per point, and push the tag:

```powershell
git tag -a v0.2.1 -m "- Faster exports`n- Fixed a crash when closing"
git push origin main
git push origin v0.2.1
```

The tag starts the Release workflow. It builds a fresh installer and portable ZIP, then publishes both to GitHub Releases with the notes from the tag. The update prompt inside Sequence shows the same list. Check the Actions page and download the published installer once before announcing the update.

Installed copies of Sequence read the latest GitHub Release. They only offer the direct installer when the release contains `SequenceSetup.exe` with a SHA-256 digest. If a release fails, fix it on `main` and publish a new patch version instead of replacing the old tag.

The local `builds` folder is ignored by Git. GitHub always creates release files from a clean checkout.

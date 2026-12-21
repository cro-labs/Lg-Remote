# Code signing policy

**Status:** releases are not signed yet. This project plans to apply to the SignPath Foundation program for open-source projects. This policy applies from the first signed release:

> Free code signing provided by [SignPath.io](https://about.signpath.io), certificate by [SignPath Foundation](https://signpath.org)

## What gets signed
Only `LG_TV_Remote.exe`, built by [GitHub Actions](.github/workflows/build.yml) from the source code in this repository. Every signed release is approved by hand.

## Team roles
- Committer and reviewer: [cro-labs](https://github.com/cro-labs)
- Approver: [cro-labs](https://github.com/cro-labs)

## Privacy
The app has no telemetry, ads or user accounts, and doesn't collect any data.

It connects to:
- **your TV**, over the local network;
- **GitHub** (`api.github.com`, `raw.githubusercontent.com`, and the release download when you choose to update), to check for a new version once a day and when you click “Check for updates”. No personal data is sent, but GitHub sees your IP address, as with any website – see the [GitHub privacy statement](https://docs.github.com/site-policy/privacy-policies/github-general-privacy-statement).

Settings, the TV's pairing key and the log stay on your PC in `%APPDATA%\LG TV Remote`.

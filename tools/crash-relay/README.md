# Crash relay

Sequence's crash window posts reports here, and the relay opens them as issues labelled `crash` and `bug`. The reporter doesn't need a GitHub account, and the GitHub token never ships inside the app.

## Set it up

1. Make a fine-grained token at github.com/settings/personal-access-tokens: only the Sequence repository, with **Issues: Read and write** and nothing else.
2. From this folder, run `npx wrangler deploy`, then `npx wrangler secret put GITHUB_TOKEN` and paste the token.
3. Put the address wrangler prints (something like `https://sequence-crash-relay.<you>.workers.dev`) into `CrashReportUrl` in `src/Sequence.App/Config.cs` and release.

It's live at `https://sequence-crash-relay.sequence-editor.workers.dev`. To change the token later, run `npx wrangler secret put GITHUB_TOKEN` from this folder; nothing in the app needs to change.

Without `CrashReportUrl`, or if the relay can't be reached, the crash window opens a filled-in GitHub issue instead, which needs the reporter to sign in.

Each address can send 5 reports a minute. The relay only accepts titles that start with `Crash: `, cuts reports off at 60,000 characters and always applies the same two labels.

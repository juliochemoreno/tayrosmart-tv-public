# TayroSmart TV — Vetro Shard

Companion of the TayroSmart TV home screen for [Vetro](https://github.com/andrearicci93/vetro).

TayroSmart TV is a native Tizen app installed on its own; a Shard bundle is text only and cannot carry it. This Shard is
its place in Vetro:

- shows whether TayroSmart TV is installed, and which version;
- makes it the launcher the Home key opens (Vetro's custom launcher), or gives the Home key back to Samsung's Home.

Get the app itself from [TayroSmart TV's releases](https://github.com/juliochemoreno/tayrosmart-tv-public/releases).

- **Connects to** Vetro's dashboard on the TV only (`127.0.0.1:8099`, `GET /dock` and `POST /dock`), no other host.
- **Reads** TayroSmart's manifest (`/opt/usr/apps/TayroSmartTV/tizen-manifest.xml`) for the installed version.
- **Stores** only the last error, in its own config.
- **Runs** no commands: no `exec` permission.

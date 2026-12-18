# TayroSmart TV — Vetro Shard

Companion of the TayroSmart TV home screen for [Vetro](https://github.com/andrearicci93/vetro).

TayroSmart TV is a native Tizen app installed on its own; a Shard bundle is text only and cannot carry it. This Shard is
its place in Vetro:

- shows whether TayroSmart TV is installed, and which version;
- makes it the launcher the Home key opens (Vetro's custom launcher), or gives the Home key back to Samsung's Home.

It talks to Vetro over its local API (`GET /dock`, `POST /dock`) and needs no `exec` permission.

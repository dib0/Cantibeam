# Cantibeam module for Bitfocus Companion

A [Companion](https://bitfocus.io/companion) module (Companion 4.0 or later) that controls Cantibeam over the
network through its [control API](../../docs/control-api.md): actions for slides, items, song sections, the screen
and stage messages; feedbacks and variables for the live state; and ready-made buttons. What users see is in
[companion/HELP.md](companion/HELP.md).

## Development

Plain JavaScript (CommonJS) on `@companion-module/base` 1.12, so Companion 4.0 and later can load it.

```sh
cd integrations/companion
npm ci
npm test                   # the module against a stand-in for Cantibeam and for Companion
npx companion-module-build # cantibeam-<version>.tgz, for Companion's Modules page
```

`build/pack-integrations.ps1` runs these and puts the package in `artifacts/integrations`.

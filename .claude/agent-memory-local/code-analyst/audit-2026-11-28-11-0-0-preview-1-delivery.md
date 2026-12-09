---
name: audit-2026-11-28-11-0-0-preview-1-delivery
description: Delivery sweep of the v11.0.0-preview.1 tag (release.yml prerelease path, pack release notes, smoke test) - no findings; what was run and how long
metadata:
  type: project
---

2026-11-28, f81ab0a, delivery lens, 12-minute box. No severe findings.

- rsync copy: the checkout has a gitignored `dist/` holding stale 6.1.0 nupkgs, so rsync must also exclude `dist`, or `rm -rf dist` before packing (CI checkouts are clean).
- `dotnet pack` with several csproj args fails MSB1008; pack at the root (the slnx) instead.
- Build+pack in scratch ~1-2 min; `./test/consumer-smoke-test.sh dist` with CI=true + OrbStack ~5 min, passes (complexindexes skipped, #333). The "FAILED JsonException" lines in its AOT output are expected refusals.
- release.yml awk notes extraction works for `11.0.0-preview.1` (14.9 KB, BSD awk); tag==Version check, `*-*` prerelease branch, globs all fine.
- Mixed pairings (EF NodaTime preview + NodaTime 10.4.0) fail loud with NU1605. Core internals unchanged v10.4.0..f81ab0a (comments only), so core-preview + satellite-10.4.0 would run.
- Restore probe needs source mapping that maps `CodoMetis.ValueRanges*` to both the local feed and nuget.org, else NU1103.

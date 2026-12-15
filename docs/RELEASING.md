# Releasing Shofli

Releases start from a tag and publish to nuget.org with **Trusted Publishing**: the workflow trades a
short-lived GitHub OIDC token for a NuGet API key that lasts one hour, so there's no long-lived key to
store or rotate.

## One-time setup

### On nuget.org

1. Sign in, open your user menu, and choose **Trusted Publishing**.
2. Add a policy:
   - **Repository Owner:** `MoaidHathot`
   - **Repository:** `Shofli`
   - **Workflow File:** `release.yml` (the file name only, without `.github/workflows/`)
   - **Environment:** `nuget.org`. This is optional; it limits the policy to the workflow's
     `nuget.org` environment.
   - **Scopes:** allow pushing new packages *and* new versions, for the package glob `Shofli*`.

   The first release creates seven package IDs, which is why the policy must allow new packages:
   `Shofli`, plus `Shofli.win-x64`, `Shofli.win-arm64`, `Shofli.linux-x64`, `Shofli.linux-arm64`,
   `Shofli.osx-x64` and `Shofli.osx-arm64`.

### On GitHub

1. Under **Settings > Secrets and variables > Actions > Variables**, add a repository variable named
   `NUGET_USER` with your nuget.org profile name (not your email address).
2. Under **Settings > Environments**, create `nuget.org`. Add yourself as a required reviewer if you
   want to approve each publish. If you skip this step, the first release creates the environment
   without protection rules.

## Cutting a release

1. Set `<VersionPrefix>` in `src/Shofli/Shofli.csproj`, for example to `0.2.0`.
2. Add a `## [0.2.0]` section to `CHANGELOG.md`. It becomes the release notes.
3. Optionally, try the packages locally first:

   ```
   ./tools/pack.ps1
   ./tools/smoke-test.ps1 -Version <the version pack.ps1 printed>
   ```

4. Commit, then tag and push:

   ```
   git tag v0.2.0
   git push origin main v0.2.0
   ```

   A tag like `v0.2.0-beta.1` publishes a prerelease. `VersionPrefix` stays `0.2.0`.

## What the workflow does

[`.github/workflows/release.yml`](../.github/workflows/release.yml) runs these jobs:

1. **validate:** the tag must be `v<VersionPrefix>`, optionally followed by `-<prerelease>`. The
   repository must be MoaidHathot/Shofli, checked by its immutable ID, so forks never publish.
2. **test:** runs the [CI workflow](../.github/workflows/ci.yml): the tests on Windows, Linux and
   macOS, plus a packaging smoke test on each.
3. **pack:** `tools/pack.ps1 -All` builds the small tool package and the six platform packages. Each
   platform package is about 100 MB, mostly that platform's Copilot runtime.
4. **verify:** installs those exact packages with `dnx` on Windows x64, Linux x64 and macOS Arm64, and
   runs `tools/smoke-test.ps1`. The smoke test also starts the bundled Copilot runtime; a Copilot
   sign-in isn't needed.
5. **publish:** gets the short-lived key with `NuGet/login`, then pushes the six platform packages
   and, last, the tool package, so `dnx Shofli` never finds a platform package missing. Pushes use
   `--skip-duplicate`, so re-running a failed publish is safe.
6. **release:** creates the GitHub release from the changelog section, with install instructions.

## Troubleshooting

- **nuget.org rejects the key or the push (401 or 403):** the policy doesn't match the run. Check the
  owner, the repository, the workflow file name, the environment, and that the scope allows new
  packages for `Shofli*`.
- **"NUGET_USER is not set":** add the repository variable described above.
- **`dnx Shofli` can't find the new version yet:** nuget.org validates and indexes new packages, which
  takes a few minutes.
- **A platform fails in verify:** the job log shows that platform's doctor checks, including why the
  Copilot runtime didn't start.

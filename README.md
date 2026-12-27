# Gay Movie Metadata for Jellyfin

<img src="assets/catalog.png" alt="Rainbow filmstrip folded into a catalog card" width="320">

One plugin for Jellyfin Server **12.4** supplies two independently selectable movie metadata sources, **GEVI** and **IAFD**. Each has its own **Identify** field, library downloader and catalog link. The sources import title, release year or date, synopsis, studios, cast and directors when available.

## Install on your server

1. Open **Dashboard → Plugins → Repositories** and add a repository named **Gay Movie Metadata**. Existing users can keep their current repository entry.

   ```text
   https://github.com/lylespears/jellyfin-adult-gay-metadata/releases/latest/download/manifest.json
   ```

2. Open **Catalog**, install **Gay Movie Metadata**, and restart Jellyfin.
3. Open **Dashboard → Plugins → Gay Movie Metadata → Settings**. Choose **Enable GEVI**, **Enable IAFD**, both, or neither, and save. Both start enabled on a fresh installation. Changes take effect on the next lookup. Turning a source off hides its Identify field and catalog link while preserving its saved IDs.
4. In **Dashboard → Libraries**, open **Manage library** for a **Movies** library. Under **Metadata downloaders (Movies)**, select the sources for that library and drag them into your preferred order. Put GEVI or IAFD above TMDb if you want Jellyfin to try that source first.

For manual installation, stop Jellyfin and extract the single plugin ZIP into a folder such as `plugins/Gay Movie Metadata_2.1.0.0/`. Place `meta.json`, the DLLs and `catalog.png` directly inside it. On a manual upgrade from v1, move the old GEVI and IAFD plugin folders out of the plugins directory while the server is stopped. Keep the plugin configurations directory and your catalog file. [Release downloads](https://github.com/lylespears/jellyfin-adult-gay-metadata/releases)

## Move from the standalone plugins

| Installed now | One-time change in Jellyfin Web |
| --- | --- |
| **IAFD** | Run **Dashboard → Scheduled Tasks → Update Plugins** and restart. Gay Movie Metadata takes IAFD's place and imports its catalog path and website preference. |
| **GEVI** | Install **Gay Movie Metadata** from the catalog, uninstall the old **GEVI** plugin, then restart. Select the sources you want in the combined settings. |
| **Both** | Run **Update Plugins** to update IAFD, uninstall the old **GEVI** plugin, then restart. Open the combined settings and enable both sources if desired. |

The movie IDs and per-library downloader order keep their original `GEVI` and `IAFD` keys. You can keep your existing matches. An IAFD-only upgrade leaves GEVI off. If standalone GEVI is still active during the transition, it handles GEVI requests until you uninstall it and restart. The combined settings page shows a notice in that case.

## Update from Jellyfin Web

Keep the repository above enabled. To update, run **Dashboard → Scheduled Tasks → Update Plugins**, then restart Jellyfin. Future releases update both sources together in one package.

## Scan or identify a movie

| | GEVI | IAFD |
| --- | --- | --- |
| Automatic scan | Searches the GEVI movie catalog using the filename title and year. | Searches the local JSON catalog by title and year. |
| Identify by ID | Paste a GEVI movie URL (`/video/…`), a scene URL (`/episode/…`), or a number. A URL selects its exact record. When a number belongs to both a movie and a scene, Identify labels both results. | Paste a film UUID or a `https://www.iafd.com/title.rme/id=…` film URL. A legacy title/year URL also works when the catalog maps it to a UUID or the website supplies one. |
| Identify by title | Offers candidates from the GEVI movie search for titles of at least three characters. | Offers candidates from the local catalog. |

Name files in Jellyfin's usual `Movie Title (Year).mkv` format. For example, a library scan of `Up Front (1994).mkv` matched GEVI film `1951` on a stock 12.4 server. Automatic matching requires one exact normalized title in a complete result set and the same year when supplied. An ambiguous title, year conflict or unavailable source leaves the choice open. A provider with its own saved ID refreshes from that record. Both providers skip title guessing when the movie already has another provider's ID.

To pick a match yourself, open **⋮ → Identify**, paste the URL or ID in the source's field, select **Search**, then choose the result and confirm. The global switch controls field visibility. The source also needs to be enabled in the movie's library to return results.

**For individual scenes in a Movies library**, paste the scene URL into the same **GEVI ID** field used for full movies. The selected scene supplies its own title, date and credits. In **Edit Metadata**, a GEVI scene is saved as `episode/<number>` and a GEVI movie as its number. Refresh and the external catalog link use that exact record. Filename-based scanning continues to search the movie catalog.

**To keep two IDs on one movie**, enter both canonical IDs in **Edit Metadata**, save, then use **Refresh metadata**. Jellyfin 12.4 replaces the movie's provider IDs with the selected result's IDs when you apply an Identify result. Applying each provider's result in succession can therefore remove the first ID. When both providers supply credits, Jellyfin starts with the first provider's list. Later providers can add details to people already listed. Put the source whose cast and director list you prefer first.

## Configure IAFD

IAFD can serve a browser challenge to ordinary server requests. In testing it returned HTTP 403 for a known film. The plugin checks a local catalog first. Its optional website lookup handles explicit film IDs and URLs when IAFD makes the record available. Filename scans always use the local catalog. Bring your own catalog for reliable IAFD matching.

Under **Dashboard → Plugins → Gay Movie Metadata → Settings**, enable IAFD and enter the absolute path to a readable JSON file on the server. For a container, use the path inside the container. Leaving the field blank uses `iafd-catalog.json` in Jellyfin's plugin configurations directory. Clear the website-lookup checkbox to use the local file exclusively.

The file is a JSON array. Each entry requires a film UUID and a title. This example uses a fictional film and UUID to show the optional fields.

```json
[
  {
    "id": "90000000-0000-4000-8000-000000000001",
    "title": "Example Film",
    "year": 1994,
    "releaseDate": "1994-03-15",
    "overview": "A synopsis from your catalog.",
    "studios": ["Example Studio"],
    "cast": ["Example Performer"],
    "directors": ["Example Director"],
    "legacyUrls": ["https://www.iafd.com/title.rme/title=example+film/year=1994"]
  }
]
```

Use a four-digit year and supply an ISO release date only if the full date is known. If both are present, their years must agree. The plugin reloads a changed file on its next lookup. A malformed update is logged and the last readable catalog at that path stays in use until the file is corrected.

## Build, package and verify

With the .NET 10 SDK and Python 3 installed, run these commands from this directory.

```sh
dotnet test MovieMetadata.slnx -c Release
python3 scripts/package.py
python3 -m unittest discover -s tests -p 'test_*.py'
```

The packager writes one ZIP, `catalog.png` and `manifest.json` to `artifacts/`. For private repository installs, pass the URL where your Jellyfin server can reach that directory, then serve those three files there. Add the resulting `manifest.json` URL under **Dashboard → Plugins → Repositories**. The default packaging URL uses loopback for same-host testing.

```sh
python3 scripts/package.py --base-url https://your-host.example/jellyfin-plugins
```

The integration check uses a disposable Jellyfin 12.4 server with its bundled Web directory, FFmpeg on your path and the package in `artifacts/`. Add `--live-gevi` to exercise GEVI's live catalog or `--live-tmdb` to verify TMDb fallback. Pass `--sources GEVI` or `--sources IAFD` to start with one source enabled.

```sh
python3 tests/server_smoke.py --server /path/to/jellyfin --live-gevi
```

To check an upgrade, download the [v1.0.1 release assets](https://github.com/lylespears/jellyfin-adult-gay-metadata/releases/tag/v1.0.1) to a directory and pass it to the migration test. This starts with the v1 plugins, installs the new package through Jellyfin and checks the saved IDs, IAFD settings and library priority after restarting.

```sh
python3 tests/migration_smoke.py --server /path/to/jellyfin --previous /path/to/v1-assets
```

## Publish a release

GitHub Actions tests both sources and packages the plugin for pull requests and pushes to `main`. To publish, update `Version` and `PackageReleaseNotes` in `Directory.Build.props`, push the commit, and push its matching version tag. For example, version `2.0.1.0` uses tag `v2.0.1`. GitHub publishes the tested ZIP, artwork and catalog together. The v1 standalone packages remain available in their original GitHub releases.

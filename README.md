# GEVI and IAFD movie providers for Jellyfin

<img src="assets/catalog.png" alt="Rainbow filmstrip folded into a catalog card" width="320">

Two independently installable metadata providers for Jellyfin Server **12.4**. Each adds a field to the stock **Identify** and **Edit Metadata** dialogs, a metadata downloader for movie libraries, and a catalog link on matched movies. They import title, release year or date, synopsis, studios, cast and directors when the source supplies them. This release handles film records and text metadata.

## Install on your server

1. Open **Dashboard → Plugins → Repositories** and add a repository named **GEVI and IAFD**. Paste this URL in the repository URL field.

   ```text
   https://github.com/lylespears/jellyfin-adult-gay-metadata/releases/latest/download/manifest.json
   ```

2. Open the plugin **Catalog**, install **GEVI**, **IAFD**, or both, then restart Jellyfin.
3. In **Dashboard → Libraries**, open **Manage library** for the intended **Movies** library. Under **Metadata downloaders (Movies)**, enable the providers you want and drag them into your preferred order. Put GEVI or IAFD above TMDb if you want Jellyfin to try that source first. Review the same setting in your other movie libraries if you want to limit where the providers run.

For a manual install, download the ZIPs you want from the [GitHub releases](https://github.com/lylespears/jellyfin-adult-gay-metadata/releases). Stop Jellyfin and extract each ZIP to its own folder under the server's plugins directory, such as `plugins/GEVI_1.0.1.0/` or `plugins/IAFD_1.0.1.0/`. Each folder should contain its own `meta.json`, DLLs and `catalog.png`. In the official Docker image the plugins directory is usually `/config/plugins`. Start Jellyfin and enable the downloaders in your library as described above.

## Update from Jellyfin Web

Keep the repository above enabled. Jellyfin's **Update Plugins** task checks for newer compatible versions of installed, enabled plugins with automatic updates enabled. To update now, open **Dashboard → Scheduled Tasks**, run **Update Plugins**, then restart Jellyfin to load the new version. Both providers use the same repository URL across releases.

## Scan or identify a movie

| | GEVI | IAFD |
| --- | --- | --- |
| Automatic scan | Searches the GEVI movie catalog using the filename title and year. | Searches the local JSON catalog by title and year. |
| Identify by ID | Paste a numeric film ID such as `1951` or a film URL such as `https://gayeroticvideoindex.com/video/1951`. | Paste a film UUID or a `https://www.iafd.com/title.rme/id=…` film URL. A legacy title/year URL also works when the catalog maps it to a UUID or the website supplies one. |
| Identify by title | Offers candidates from the GEVI movie search for titles of at least three characters. | Offers candidates from the local catalog. |

Name files in Jellyfin's usual `Movie Title (Year).mkv` format. For example, a library scan of `Up Front (1994).mkv` matched GEVI film `1951` on a stock 12.4 server. Automatic matching requires one exact normalized title in a complete result set and the same year when supplied. An ambiguous title, year conflict or unavailable source leaves the choice open. A provider with its own saved ID refreshes from that record. Both providers skip title guessing when the movie already has another provider's ID.

To pick a match yourself, open the movie's **⋮ → Identify**, paste its ID or film URL in the corresponding field, select **Search**, then choose the result and confirm. A downloader must be enabled for that movie's library to return results. Its ID field can appear as long as the plugin is installed.

**To keep two IDs on one movie**, enter both canonical IDs in **Edit Metadata**, save, then use **Refresh metadata**. Jellyfin 12.4 replaces the movie's provider IDs with the selected result's IDs when you apply an Identify result. Applying each provider's result in succession can therefore remove the first ID. When both providers supply credits, Jellyfin starts with the first provider's list. Later providers can add details to people already listed. Put the source whose cast and director list you prefer first.

## Configure IAFD

IAFD can serve a browser challenge to ordinary server requests. In testing it returned HTTP 403 for a known film. The plugin checks a local catalog first. Its optional website lookup handles explicit film IDs and URLs when IAFD makes the record available. Filename scans always use the local catalog. Bring your own catalog for reliable IAFD matching.

Under **Dashboard → Plugins → IAFD**, enter the absolute path to a readable JSON file on the server. For a container, use the path inside the container. Leaving the field blank uses `iafd-catalog.json` in Jellyfin's plugin configurations directory. Clear the website-lookup checkbox to use the local file exclusively.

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

The packager writes both independent ZIPs, `catalog.png` and `manifest.json` to `artifacts/`. For private repository installs, pass the URL where your Jellyfin server can reach that directory, then serve those four files there. Add the resulting `manifest.json` URL under **Dashboard → Plugins → Repositories**. The default packaging URL uses loopback for same-host testing.

```sh
python3 scripts/package.py --base-url https://your-host.example/jellyfin-plugins
```

The integration check uses a disposable Jellyfin 12.4 server with its bundled Web directory, FFmpeg on your path and the ZIPs in `artifacts/`. Add `--live-gevi` to exercise GEVI's live catalog or `--live-tmdb` to verify that TMDb can still identify a movie the selected providers miss. Pass `--plugins GEVI` or `--plugins IAFD` to test either plugin on its own.

```sh
python3 tests/server_smoke.py --server /path/to/jellyfin --live-gevi
```

## Publish a release

GitHub Actions tests and packages both plugins for pull requests and pushes to `main`. To publish, update `Version` and `PackageReleaseNotes` in `Directory.Build.props`, push the commit, and push its matching version tag. For example, version `1.0.2.0` uses tag `v1.0.2`. GitHub builds the tag, publishes the tested ZIPs and artwork together, and updates the Jellyfin catalog with the new checksums and earlier versions.

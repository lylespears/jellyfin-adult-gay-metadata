# Gay Movie Metadata for Jellyfin

<img src="assets/catalog.png" alt="Rainbow filmstrip folded into a catalog card" width="320">

One plugin for Jellyfin Server **12.4** supplies two independently selectable movie metadata sources. **GEVI** finds movies and individual scenes. **IAFD** finds film IDs and available credits in a small Wikidata index that Jellyfin downloads and refreshes for you. Each source has its own **Identify** field, library downloader and catalog link. [Usage examples](#scan-or-identify-a-movie)

## Install on your server

1. Open **Dashboard → Plugins → Repositories** and add a repository named **Gay Movie Metadata**. Existing users can keep their current repository entry.

   ```text
   https://github.com/lylespears/jellyfin-adult-gay-metadata/releases/latest/download/manifest.json
   ```

2. Open **Catalog**, install **Gay Movie Metadata**, and restart Jellyfin.
3. Open **Dashboard → Plugins → Gay Movie Metadata → Settings**. Choose **Enable GEVI**, **Enable IAFD**, both, or neither, and save. Both start enabled on a fresh installation. Changes take effect on the next lookup. Turning a source off hides its Identify field and catalog link while preserving its saved IDs.
4. In **Dashboard → Libraries**, open **Manage library** for a **Movies** library. Under **Metadata downloaders (Movies)**, select the sources for that library and drag them into your preferred order. Put GEVI or IAFD above TMDb if you want Jellyfin to try that source first.

For manual installation, stop Jellyfin and extract the single plugin ZIP into a folder such as `plugins/Gay Movie Metadata_2.5.0.0/`. Place `meta.json`, the DLLs and `catalog.png` directly inside it. On a manual upgrade from v1, move the old GEVI and IAFD plugin folders out of the plugins directory while the server is stopped. Keep the plugin configurations directory and any custom catalog file. [Release downloads](https://github.com/lylespears/jellyfin-adult-gay-metadata/releases)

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

Open a movie or a scene in a **Movies** library and choose **⋮ → Identify**. To search without an ID, use **Search** beside **GEVI ID** or **IAFD ID**, then choose the input.

| Choice | What Jellyfin searches |
| --- | --- |
| **Movie name** | The item's current display name. Enter a different title in the dialog's **Name** field to search that title instead. |
| **Filename** | The actual video filename. Use this when the display name is wrong or the filename includes the studio, performers or release year. |

**Review search results** shows what was searched and the matches from that provider. Each row shows the catalog ID, whether it is a movie or scene, and any available artwork, year, studio and cast. For example, a GEVI movie can have ID `1951` while the scene with the same number has ID `episode/1951`.

Choose a row and click **Continue** to reach Jellyfin’s confirmation. A single match is preselected and still waits for **Continue**. **Back** lets you revisit the selection. **Cancel** returns to Identify with your name, year and IDs intact, including when there are no matches. On the confirmation screen, choose whether to **Replace existing images**, then click **OK** to apply the match.

An entered **Year** narrows the search. To look up a known ID directly, paste it into its provider field and use the usual **Search** button at the bottom of Identify.

The inline buttons are included when Jellyfin Server 12.4 serves Jellyfin Web. Reload the Web page after updating the plugin. Separately hosted Web clients and native apps can use their ordinary Identify controls and the server-side matcher. A separately hosted 12.4 Web build can also load the included [Identify script](src/Jellyfin.Plugin.GayMovieMetadata/Web/identify.js) as a deferred script in its own Web entry page.

**If GEVI ID is missing**, open **Dashboard → Plugins → Gay Movie Metadata → Settings**, turn on **Enable GEVI**, save, then reopen Identify on a movie. The library can list both downloaders as enabled while this separate server-wide switch is off. This can happen after an IAFD-only upgrade or when standalone GEVI was disabled or removed before the first combined-plugin restart. If the settings page reports that standalone GEVI is active, complete the [standalone migration](#move-from-the-standalone-plugins). The fields appear on movies, including scenes stored as movies. TV episodes and movie extras have their own metadata types.

### GEVI examples

Since **v2.1.0**, the same **GEVI ID** field accepts full movies and individual scenes. GEVI uses the number `1951` for two different records. Pasting the full URL selects which one to look up.

| Paste into **GEVI ID** | What Identify returns | Saved GEVI ID |
| --- | --- | --- |
| `https://gayeroticvideoindex.com/video/1951` | The movie *Up Front* (1994) | `1951` |
| `https://gayeroticvideoindex.com/episode/1951` | The scene *Ennio Guardi & Justin Conway Raw* (2013) | `episode/1951` |
| `1951` | Both titles, labeled `(movie)` and `(scene)`. Choose the one that matches your file. | `1951` or `episode/1951`, according to your choice |

For a scene file, choose the scene to get its own title, date and cast. You can see the saved ID in **⋮ → Edit Metadata**. **Refresh metadata** and the GEVI link both use that same record.

### GEVI covers, cast photos and scene details

Starting with **v2.4.0**, GEVI supplies these details on Identify and on library scans.

| In Jellyfin | What GEVI supplies |
| --- | --- |
| Movie poster | The front cover from the movie's cover gallery. For example, movie `1951` has a front and a back cover. Jellyfin gets the full-size front cover as its **Primary** image. A standalone scene can use its own still when one is published. |
| Cast and actor pages | Each credited actor gets their GEVI performer ID and profile link when GEVI identifies them unambiguously. The movie's cast gallery supplies available portraits for actors missing a picture. Refreshing an actor can also retrieve the portrait from their linked performer page. IMDb and TMDb links on a person page show other saved IDs. |
| Movie overview | The synopsis followed by the numbered scenes in GEVI order, including the titles, credited performers and descriptions listed on the movie page. A scene listing with only a title and cast still appears. Select **Show more** to expand a long overview. |

For a movie you already identified, use its saved GEVI ID to update the existing entry.

1. In **Dashboard → Libraries → Manage library**, enable **GEVI** under **Image fetchers (Movies)** and move it first if you prefer its covers. Also put GEVI first under **Metadata downloaders (Movies)** if you want its synopsis and credits.
2. Open the movie and choose **⋮ → Refresh metadata → Replace all metadata** to refresh the existing synopsis and cast using the saved GEVI ID. Leave **Replace existing images** unchecked to keep current artwork and fill missing images. This refresh also updates other unlocked metadata on that movie.
3. If the movie already has a poster or a video thumbnail you want to change, use **⋮ → Edit images** and choose the **GEVI** front cover for **Primary**. The same image picker on an actor page can show the portrait for their saved GEVI performer ID.

### IAFD examples

With IAFD and its automatic index enabled, these public examples all find *Up Front* (1994) in the same **IAFD ID** field. The film ID comes from Wikidata, along with the credits available there. [Public film record](https://www.wikidata.org/wiki/Q50376014)

| Input | Paste into **IAFD ID** |
| --- | --- |
| Film UUID | `b97aa74c-1285-4852-af36-9c6fb8044689` |
| Film URL | `https://www.iafd.com/title.rme/id=b97aa74c-1285-4852-af36-9c6fb8044689` |
| Older title/year URL with a published mapping | `https://www.iafd.com/title.rme/title=up+front/year=1994` |

When a valid IAFD film URL or UUID has no result, the bundled Jellyfin Web client offers **Save link only**. Review the movie and link, then confirm. This saves the external link while preserving the item’s existing title, credits, artwork and provider IDs. The regular metadata editor also accepts a film URL under **⋮ → Edit metadata → IAFD ID**. A saved GEVI scene is excluded from automatic IAFD film matching.

### Automatic library scans

Jellyfin's built-in **Scan Media Library** task and new-file scans use the same candidate search, ranking and detail verification as the Identify buttons. Put GEVI or IAFD first in the library's downloader order to give it the first chance to identify a new file.

| Filename | What the matcher can use |
| --- | --- |
| `Up Front (1994).mkv` | The title and year match GEVI movie `1951`. |
| `Badpuppy - Ennio Guardi & Justin Conway Raw - Ennio Guardi & Justin Conway (2013).mkv` | GEVI can find the scene in Badpuppy's episode list and check its title, year and cast. The saved ID is `episode/1951`. |
| `Boys in the Sand - Casey Donovan (1971).mkv` | IAFD finds the film using its title, year and performer in the downloaded index. |
| `Example Studio - Example Performer (1994).mkv` | Matching credits can produce suggestions in Identify. A scan needs a matching title to save an ID. |

The matcher reads the filename, removes the extension and common release tags, and tries plausible titles. It recognizes forms such as `Studio - Title`, `Title - Cast` and `Studio - Title - Cast`, and keeps installment numbers such as *Part 2*. A generic filename such as `movie.mkv` lets the scan use Jellyfin's item name. If an unstructured filename produces a complete search with no hits, the scan can also try the item name. GEVI receives the search terms its website needs. IAFD title and filename comparisons run on the Jellyfin server.

A scan saves a unique, verified title match. When it infers a title from several filename fields, it also checks the catalog's studio or cast. A conflicting year, contradictory credits, an incomplete result page or two equally plausible records leave the item available for manual review. Identify can show those candidates for you to choose from. Existing provider IDs take priority on refresh.

GEVI's public title search covers movies. The plugin can also search scene lists through a recognizable studio or performer in the filename or name. A scene title alone may have no discoverable listing. Its full GEVI scene URL still works in **GEVI ID**. Wikidata covers a subset of IAFD films. GEVI is the preferred source for scenes.

If a movie already has a TMDb or IMDb movie ID, the IAFD provider checks for an exact, unique Wikidata mapping. When both IDs are present they must identify the same film. For example, TMDb `154123` and IMDb `tt0181990` map to IAFD `3c3b0fc3-7b8a-4352-bea8-c7dee442ebd6` for *Boys in the Sand*. A completed library scan can attach that IAFD link to an existing movie while keeping its title, synopsis, people, artwork and other IDs. Locked items, disabled libraries and GEVI scene IDs are skipped. [Public film record](https://www.wikidata.org/wiki/Q4345631)

### Keep both source IDs on one item

If you know both IDs for the same movie, **Save link only** or **⋮ → Edit Metadata** can attach an IAFD link alongside GEVI. Applying a verified IAFD cross-reference to an existing TMDb or IMDb match also adds only its IAFD link. For other Identify results, Jellyfin’s ordinary **Apply** replaces the previous match. When both independent sources supply credits on refresh, put the preferred source first in the library's downloader order.

## Configure IAFD

The automatic Wikidata index is enabled by default. Jellyfin fetches it on the first lookup and refreshes it weekly. To refresh immediately, run **Dashboard → Scheduled Tasks → Refresh Wikidata film index**. Subsequent searches use the saved copy, including when Wikidata is temporarily unavailable. The download contains public film records. Your filenames, library titles and provider IDs stay on your server during index updates. [Wikidata film IDs](https://www.wikidata.org/wiki/Property:P12654) · [Wikidata data license](https://www.wikidata.org/wiki/Wikidata:Licensing)

An existing local catalog remains available as an optional supplement and takes precedence for the same film ID. Under **Dashboard → Plugins → Gay Movie Metadata → Settings → Optional catalog and website lookup**, enter the absolute path on the server. A blank path also recognizes an existing `iafd-catalog.json` in Jellyfin’s plugin configurations directory. The optional IAFD website lookup is limited to explicit IDs and URLs. IAFD may return a browser challenge. For a fully offline custom catalog, turn off both the Wikidata download and website lookup.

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

The integration check uses a disposable Jellyfin 12.4 server with its bundled Web directory, FFmpeg on your path and the package in `artifacts/`. Add `--live-gevi` to exercise GEVI's live catalog or `--live-tmdb` to verify TMDb fallback. Pass `--sources GEVI` or `--sources IAFD` to start with one source enabled. To click the inline search buttons and confirm the resulting matches in Jellyfin Web, add `--browser` with Node.js, Playwright and Chromium installed.

```sh
python3 tests/server_smoke.py --server /path/to/jellyfin --live-gevi
```

The Wikidata integration test exercises the real index download, automatic library scan, existing TMDb/IMDb links and native Identify confirmation on a disposable server.

```sh
python3 tests/wikidata_smoke.py --server /path/to/jellyfin
```

To check an upgrade, download the [v1.0.1 release assets](https://github.com/lylespears/jellyfin-adult-gay-metadata/releases/tag/v1.0.1) to a directory and pass it to the migration test. This starts with the v1 plugins, installs the new package through Jellyfin and checks the saved IDs, IAFD settings and library priority after restarting.

```sh
python3 tests/migration_smoke.py --server /path/to/jellyfin --previous /path/to/v1-assets
```

## Publish a release

GitHub Actions tests both sources and packages the plugin for pull requests and pushes to `main`. To publish, update `Version` and `PackageReleaseNotes` in `Directory.Build.props`, push the commit, and push its matching version tag. For example, version `2.0.1.0` uses tag `v2.0.1`. GitHub publishes the tested ZIP, artwork and catalog together. The v1 standalone packages remain available in their original GitHub releases.

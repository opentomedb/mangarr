# Changelog

Mangarr's user-facing changes, newest first. Each beta image also carries a build number
(`10.0.0.N`, shown in System → Status); the release notes on GitHub give both.

## 0.1.0-beta.10

### Upgrading

- No migration and no settings change. Two behaviours differ from beta.9 without any switch: a multi-volume
  pack whose title carries an explicit range is grabbed when it fills a monitored volume that has no file
  (the siblings you already have are kept at import), and an indexer's stated retry window is honoured as
  stated instead of being rounded up to the next back-off step. The new "Series Query Only" indexer
  setting is off until you turn it on.

### Grabs

- **A pack is grabbed for the volume it fills.** A multi-volume release ("Series v01-v16") used to be
  rejected as soon as any volume in it already had a file at cutoff, of equal quality, or managed outside
  Mangarr, so a volume whose only copy sits inside such a pack stayed missing for good. A pack whose title
  carries an explicit range and that holds a monitored volume with no file is grabbed; at import the
  siblings the library already holds are kept ("Pack sibling kept"), only a file the quality profile calls
  a real upgrade replaces one, and the download leaves the queue once every monitored hole is filled. A
  pack whose range did not hold the volume stays in the queue as import-failed, where it blocks a re-grab
  until removed; a range-less whole-series batch is still rejected as before.
- **An indexer's stated retry window is honoured as stated.** A 429 with "try again in 1 h 48" used to
  disable the indexer for the next escalation step above it (3 h) and leave the failure ladder there, so
  the next 429 waited 6 h; the wait is now the stated window (or the back-off already earned by real
  failures, if longer), and a 429 that names its window no longer climbs the ladder.
- **"Series Query Only" on a Newznab or Torznab indexer.** For an indexer with a daily request cap
  (a private tracker reached through Prowlarr may allow 100 queries a day), every search leg sends one
  query, the series name in the class's categories, instead of the fielded, subtitle, volume and alias
  variants; the results are matched to the wanted volumes locally. Off by default; Prowlarr's sync keeps
  the setting.
- **A light-novel audiobook whose Audible title carries "(Light Novel)" mid-title is found again.** The
  tag went into the tracker query word for word, no listing contains it, and the query's lone unrelated
  hit stopped the fallback searches, so the volume stayed missing while its siblings were grabbed. The
  edition tag is cut from the query wherever it sits.

### UI

- **A quote in the instance name no longer blanks the UI.** The page settings the frontend loads first
  (`initialize.json`) were written by string interpolation, so an instance name, URL base, theme or
  branch value containing `"` or `\` produced invalid JSON and a blank page until config.xml was
  edited by hand. The document is serialised now.

## 0.1.0-beta.9

### Upgrading

- The first refresh of each series after upgrading downloads its Google covers once more: the
  poster-size form is a new URL, so each cover is fetched at the new size during the series' next
  scheduled refresh, within the daily Google quota. The Open Library covers that archive.org serves are
  fetched once more too, so the source record below exists for them. A download the new shape check
  turns away leaves the stored cover in place. Downgrading afterwards does not restore the previous
  image files.

### Covers

- **Sharper covers from Google Books.** A volume's Google cover, scan or catalogue thumbnail, is now
  fetched at poster size (the `fife=w800` form the series poster has used since September) instead of
  the URL the record declares. Measured on a real library: 304 volume covers were 128 px catalogue
  thumbnails (300 px at poster size), and 119 "publisher scan" covers were served at 128 px at every
  zoom while the poster-size form returned the 800 px scan. Existing covers update on the series'
  next refresh.
- **Catalogue covers at their original size.** The OpenTome catalogue now carries Open Library
  covers as the original upload instead of the 500 px "L" variant (half of a real library's sample
  were 600 px or wider as uploaded). Mangarr picks that up with its next catalogue update and the
  series' next refresh.
- **The ebook record's scan where the catalogue record has only a thumbnail.** Google's catalogue
  record for a volume often holds a 128 px thumbnail while the Play Books record of the same volume
  holds the 800 px scan. Mangarr only looked that record up when a volume was missing data; it now
  also looks it up when a volume's cover is a Google thumbnail and takes the scan, so a series like
  that gets sharp volume covers and a sharp poster (volume one's). One lookup per such volume,
  cached, within the daily Google quota.
- **A title search no longer takes a spin-off's or the other format's cover.** Google's title search
  accepted any record whose title began with the series name, so Elfin Trail volumes took 100 Years
  Quest and City Hero covers, Blade Arc Online took Alternative Gun Gale Online, Lone Ascension took
  Lone Ascension: Arise, and a manga series took its light novel's covers because the "(light novel)"
  tag was stripped before comparing. A hit now has to name this volume: nothing but a volume marker
  between the series name and the number, the number the volume's own, and an edition tag, if any,
  of this library's format. A record titled with the bare series name counts as volume one's only,
  and a title naming a range or a bundle ("Vol. 1-3", "3-in-1", omnibus) is no single volume's.
- **A spin-off cover the old search stored is no longer kept.** A refresh that ends with only the
  series poster for a volume keeps the Google cover it already had, so that a volume Google's search
  no longer finds keeps its sharp cover. That rule also kept the wrong covers the old search had
  taken whenever the volume's own record has no cover. The cover a rejected hit offered is now
  remembered for the pass, and a stored cover that is the same Google record is replaced by the
  poster instead, so a library upgrading from beta.8 sheds those covers on its own.
- **A download that is not cover-shaped is dropped.** A landscape image or one under 150 px tall (the
  800x128 white strip Google answers for some records, Open Library's 60x40 placeholder) is checked
  before it replaces the file on disk and discarded instead of being shown as the cover. A volume
  that had a good cover keeps it; one that had none shows the placeholder until the next refresh
  tries anew.
- **An Open Library cover served by archive.org is no longer downloaded on every refresh.** About
  half of a library's Open Library covers redirect to archive.org, whose response carries no size or
  date, so the check that decides whether the stored file is current could never say yes and fetched
  the cover again each refresh (since the first Open Library covers). A stored cover now records the
  URL it came from beside the file, and a server that offers nothing to compare counts the file as
  current when it came from the same URL. A cover whose URL changed still downloads.
- **A Google cover kept from the stored row is kept at poster size.** When a refresh ends with only the
  series poster for a volume, Mangarr keeps the Google cover it already had rather than downgrading;
  that kept cover now carries the poster-size form too, so one stored before that form existed is
  re-downloaded at 300 or 800 px instead of staying a 128 px thumbnail.
- **A cover whose source changed is re-downloaded.** The "already have it" check compared sizes
  only when the server answered a one-byte range request with a Content-Range; Open Library answers
  the whole file for covers it still serves itself, so the check fell back to the modification date,
  which the 500 px copy and the original share, and the original was never fetched. The plain
  Content-Length is compared now.

### UI

- **The login page follows the theme.** Settings → UI → Theme now applies to the sign-in page as
  well: dark uses the app's dark palette, auto follows the device, light stays as it was.

## 0.1.0-beta.8

### Naming

- **`{Volume Title}` in the volume file naming format.** The volume's own title, as the series
  page shows it after "Vol. N:", is a naming token (`{Volume CleanTitle}` strips the punctuation,
  like the other Clean tokens). It is empty for a volume the catalogue has no title for, and an
  empty token takes the separators written inside its braces with it, so a format such as
  `{Author Name} - Vol. {Volume:00}{ - Volume Title}` names those files exactly as before. The
  token list in the naming settings now shows `{Volume}` and `{Volume:000}` too. Asked for in
  GitHub issue #3.

### Grabs

- **A release that states no format is never an upgrade over a file on disk.** A volume-tokened
  title with no format token ("Sample Saga v01-v12") is graded CBZ for manga, EPUB for a light novel
  and Unknown Audio for audiobook wording, so the right profile can rank it; that grade is a guess,
  and until now it counted as an upgrade over a CBR or PDF already in the library. One such torrent
  pack was grabbed over twelve CBR volumes and held the same files byte for byte, so every import
  failed. A guessed grade still fills a missing volume and still replaces a chapter-built stand-in;
  only the "better than what is on disk" claim is refused, with the reason shown in the search
  results. An interactive grab still takes whatever you pick.

### Build

- **The tree builds clean with its own rules on.** A plain `dotnet build src/Readarr.sln` with the
  .NET 6 SDK now passes with the analyzers running and warnings as errors, which is how the Build
  workflow checks every push and pull request; the "analyzers off" build advice is gone from
  CONTRIBUTING. StyleCop moved to the release the other *arr projects build with (1.2.0-beta.556),
  which understands C# records; the style violations that had built up were fixed.
- **Dependency advisories cleared.** MailKit 4.8.0 → 4.18.2 (with MimeKit), ImageSharp 3.1.7 → 3.2.0
  and ImageSharp.Drawing 2.1.5 → 2.2.0. Those ImageSharp releases check a Six Labors licence when they
  build; Mangarr's Community key (assembly-scoped, free for open source, no personal data in it) is
  committed as `src/sixlabors.lic`, so a plain build still just works.

## 0.1.0-beta.7

### Fixes

- **Scene "HYBRiD … eBook" releases are read as PDFs.** Their names say nothing about the format, so
  they were graded CBZ, and a profile whose cutoff is CBZ took them every week as upgrades for CBR
  volumes; the files then arrived as PDFs and were refused at import. They now grade PDF from the
  name and are only taken where PDF is wanted. The real file type is still checked at import.
- **A cut-down volume file is refused.** A volume holding under two thirds of the pages the catalogue
  lists for it is refused: "Holds 112 pages; the catalogue lists 192 for this volume". Nothing is
  refused when the count is unknown (no catalogue count, an archive that cannot be read, a `.cbr`, a
  volume built from chapters, a light novel). Manual import can still take the file.
- **A number in another script no longer stops a release from being read.** A volume or chapter
  number written in full-width or Arabic-Indic digits used to throw an error. Such a title now names
  no volume and no chapter, and the rest of the release name is read as before.
- **A monthly pack already in your torrent client no longer raises a warning every day.** Mangarr
  never touches a torrent it did not add. When the pack that holds a wanted volume is already in the
  client, the log notes it and gives the choice: remove that torrent so Mangarr can grab the pack, or
  import the volumes by hand.

### Metadata

- **ComicInfo carries a volume's own title.** Where the catalogue has one, the `<Title>` field reads
  `<Series>: <title> (Vol. N)`. The metadata embed rewrites the archives of titled volumes at its next
  pass.

### Catalogue

- opentome-2026-11-08: English volumes with a confirmed chapter list went from 10,917 to 11,112.
  German editions keep their ids when the national library re-keys a record, and a new edition line
  is named with its edition ("– Perfect Edition").

## 0.1.0-beta.6

### Volume titles and chapters

- **Manga volumes show their own title.** Where the catalogue has one, a volume reads
  `Vol. 1: <title>` on the series page and in the Wanted lists, and `<Series>: <title> (Vol. 1)` on
  its own page. A volume without a title reads `Vol. 1` as before. Titles appear after a series'
  next refresh.
- **A volume's chapters.** The series page has a Chapters column ("72–81") and the volume page says
  "Chapters 72–81". They are shown only where the catalogue's chapter list is confirmed by the
  volume before or after it. The column hides itself for a series without any.

### Fixes

- **A one-file download with a cut-off file name no longer gets stuck.** When a release of one
  volume holds one file and its name carries no volume number, Mangarr takes the volume the release
  named. Manual import proposes that volume too.

### Catalogue

- Chapter lists are read in full (opentome-2026-11-06): English volumes with a confirmed chapter
  list went from 8,570 to 10,917.

## 0.1.0-beta.5

### Fan translations are treated as stand-ins (off by default)

- **New quality: CBZ (fan translation).** It is the lowest grade and it is unticked in every profile,
  so nothing changes unless you tick it. A release, folder or file marked `(Fan translation` gets it.
- **A fan copy is a stand-in.** Any official copy replaces it automatically: a volume built from
  official chapters, a volume from a monthly pack, or the full volume. This also happens in a profile
  that does not allow upgrades. The order is: fan translation, then built from official chapters,
  then the official volume.
- Mangarr looks for official copies first and takes a fan copy last, and only once a volume has been
  out for 14 days.
- Mangarr downloads nothing from manga sites and ships no tool that does. A fan copy reaches it like
  any other release: from an indexer and download client you add yourself, or as a file you import
  by hand.
- The volume page and the notifications say when a file is a fan translation.

### Fixes

- **A volume is built from chapters only when its chapter list is confirmed.** Some catalogue lists
  held only a volume's first chapter, and Mangarr could take that one chapter for the whole volume.
  A list is now used only when the list of the volume before or after it continues it without a gap
  or an overlap.

## 0.1.0-beta.4

### Volumes built from chapters

- **A missing manga volume can be built from official chapter releases.** When no full volume can
  be found, Mangarr also searches for chapter packs marked `(Digital)`. If one pack holds every
  chapter the catalogue lists for a volume, Mangarr builds that volume into one CBZ and imports it.
  Scanlations are never used, and a volume is only built when every one of its chapters is there.
- The volume page labels the file "Built from chapters 72–81", and its quality shows as
  CBZ (chapters). The import notification says "{Series} Vol. 9 built from chapters 72–81".
- A built volume opens with its cover (when Mangarr already has it) and ends with a closing page that
  says which chapters it was built from.
- **The full volume still wins.** When the real volume turns up later, it replaces the built copy
  automatically, and the notification says so.
- On by default. To turn it off everywhere, untick **Build volumes from chapters** in
  Settings → Media Management. To turn it off for one series, untick it in that series' Edit
  window. Light novels are not affected.

### Volumes from monthly packs

- **A missing manga volume can be taken from a monthly multi-series pack.** When a volume has no single
  release three days after it came out, Mangarr looks for monthly "Volumes Update (Digital)" torrent
  packs, picks the files that are exactly that volume, and downloads only those files from the pack.
  Scanlations, volume ranges and chapter files are never used, and MyAnonamouse is never searched for packs.
- Works with qBittorrent only. The order is: the single volume, then a monthly pack, then built from chapters;
  a pack volume replaces a volume built from chapters.
- Mangarr reads a pack's file list from its .torrent file, so the indexer must offer .torrent downloads:
  for Nyaa in Prowlarr, untick **Prefer Magnet Links** (it is ticked by default). A pack offered only
  as a magnet link is skipped. Packs already in qBittorrent that Mangarr did not grab are left alone.
- On by default. To turn it off, untick **Use monthly volume packs** in Settings → Media Management.
  Light novels are not affected.

### Fixes

- A volume built from chapters kept its CBZ (chapters) grade only until the next refresh: the rescan
  regraded it as a plain CBZ, so the official volume no longer counted as an upgrade over it. The
  grade now survives a rescan.
- Edit Series showed an empty Max Volume box even when a limit was set.
- A light-novel series no longer grabs digital manga rips. A volume release that says "(Digital)" and
  carries no ebook signal ("Series v03 (2022) (Digital) (group)") used to be treated as an EPUB,
  downloaded, then failed as an archive; it is now refused before the grab.

## 0.1.0-beta.3

### Covers

- **Sharper covers.** A medium or large Google Books scan now replaces the catalogue's cover, which
  is about 500 px at best. This applies both to a series' poster (taken from volume 1) and to each
  volume. MangaDex's English art and covers you pinned still come first.
- When volume 1 has no English cover anywhere, a later volume's English cover becomes the poster
  instead of AniList's Japanese art.
- A volume keeps the Google cover it already had when a refresh can only offer the series poster.
- Pinned covers now apply to series whose stored name differs from the catalogue's spelling.

### Google Books

- **Works through Google's search outage.** Since mid-October Google Books answers nothing to
  `isbn:` and `intitle:` searches. Mangarr now falls back to a plain-words search, checks that the
  hit names the series, and never replaces a good stored record with an empty one. After 25 empty
  `intitle:` answers in a row it stops asking for 6 hours, then tries again.
- **Lookups are remembered.** Title-search answers are stored on disk (`metadata/googlebooks-title-cache.json`):
  30 days for an answer, 7 days for "no match". The nightly refresh no longer spends the daily
  quota on the same searches every day.
- Plain-words searches drop punctuation Google reads as operators, and ask for "Series Vol N"
  before the bare number.

### PDFs

- **PDFs that are not one image per page now convert.** A page drawn from a single JPEG is still
  copied as is. Any other page, for example layered images, overlays, vector lettering or text, is
  rendered at the volume's own resolution (capped at 600 dpi). Black-and-white line art comes out
  as grayscale PNG, everything else as high-quality JPEG.
- A JPEG page with lettering drawn over it is detected and rendered, so the lettering isn't lost.

### Light novels

- **Volumes you already own are not downloaded again.** When a refresh finds new volumes, Mangarr
  first looks for them in Calibre and Audiobookshelf, then searches only for what is still missing.
- Calibre 9.16: an upgraded EPUB is stored as a proper EPUB format again (it was saved as
  "_EPUB" and Mangarr lost track of the file).

### Interface

- **Volumes → Missing** leaves out volumes that are not out yet. A volume counts as missing from
  its release date onward; a volume without a date still counts.
- The Manga / Light Novels switch shows just the library names, without counts.

## 0.1.0-beta.2

### Matching

- **A manga series takes the catalogue's manga line** even when a light-novel line carries the
  series' exact name and the manga line has it only as an alternate name. Light novels likewise
  prefer novel lines. Existing series move to the right line on their next refresh.
- A light novel whose catalogue line is named "… (novel series)" is found again on refresh;
  before, the entry stayed empty.
- When you kept your own name for a series, AniList's English title is now one of its alternate
  names, so releases named after the English title are no longer rejected as another series.

### Downloads

- A release that was already imported is not grabbed again when another indexer lists it under a
  slightly different name.
- A finished download whose title is in a language the series doesn't take is failed
  (blocklisted, then searched again) instead of imported. In search results, a release Mangarr
  can't parse is still checked against the series' language rule, and that reason shows first.

### Editions

- **Korean and Chinese editions.** Volume labels (5권, 第5卷), release-name parsing and search
  tokens, like French, German and Japanese ones. For a series whose catalogue line is a manhwa or
  manhua, AniList's country of origin guards the binding, so a same-titled Japanese entry is not
  picked by mistake. Manhwa and manhua totals count print volumes only, so webtoon seasons no
  longer appear as Coming Soon rows.
- **Release names in Korean or Chinese** (Hangul, or a volume marker such as 第5卷) now count as
  that language: an English series rejects them, as it already did for Japanese names, and a
  Korean or Chinese edition accepts them.
- Existing Korean- or Chinese-edition series keep their names; on their next refresh their volume
  titles (and Calibre titles) read 5권 / 第5卷 instead of Vol. 5.

### PDFs

- PDF originals: choose the folder they are kept in (a dedicated empty folder) and optionally delete them after N days (Media Management). Defaults are unchanged.
- The nightly PDF sweep leaves alone a PDF it refused (not one image per page) until the file
  changes; the volume's own Convert action still tries it. A PDF whose CBZ already exists is
  skipped before anything is extracted.

### Health

- When a root folder can't be written to, the log now says why.

## 0.1.0-beta.1

The first public beta. Everything below is new compared with Readarr.

### Libraries

- **Manga library.** A series has volumes, each a single archive: CBZ, CBR, ZIP, RAR or PDF.
  Volume packs ("Vol. 1-13") map to every volume they hold.
- **Light-novel library.** Each volume has an ebook edition (EPUB, with AZW3 as a fallback and
  PDF as an opt-in) and an audiobook edition (M4B, FLAC, MP3), searched and imported separately
  with their own profiles, **Light Novel EPUB** and **Light Novel Audio**.
- The series and volume lists, Add New, Library Import, Collections and Wanted have **Manga |
  Light Novels** tabs; Wanted also filters light novels by edition (ebook, audiobook).
- **Collections** group franchises published as several series (arcs, spin-offs, side stories)
  so you can add them together.
- **Library Import** suggests the right library and root folder for each folder.

### Metadata

- **OpenTome catalogue.** Per-volume release dates, ISBNs and page counts from an open catalogue,
  downloaded on first start and kept up to date automatically (System → Tasks → Metadata Update
  checks now).
- Live sources layered on top: AniList (matching, covers, synopsis, ratings), MangaDex (volume
  counts of ongoing series, English covers), MangaUpdates, Google Books (dates, ISBNs, blurbs,
  covers) and Open Library.
- **English covers first.** Volume covers and series posters prefer the English edition's art.
- **Fix Match** changes which AniList entry a series is matched to.
- **Pins.** Fix a volume's release date, page count, ISBN or cover yourself; a pin survives every
  refresh.
- **Suggest a Correction** on series and volume pages opens a prefilled OpenTome report.
- Light-novel audiobooks are identified from the Audible catalogue: title, runtime and release
  date. An audiobook released inside another volume's file shows as "Covered by Vol. N". An
  audiobook that isn't out yet isn't counted as missing.

### Editions

- **Preferred Edition** (Settings → UI → Language): collect the French, German or Japanese
  edition of new series instead of the English one: its volume count, dates, ISBNs, covers and
  local name, and only releases in that language.
- **Change Edition** switches an existing series to another market edition.
- English series reject releases tagged with another language.

### Files

- **Flat volume names.** New installs rename every volume into its series folder as
  `<Series> - Vol. 01.cbz`, the layout Komga and Kavita read as one series. Light-novel volumes
  keep a `<Series> - Vol. N` folder each for the ebook and audiobook.
- **ComicInfo.xml** is written into downloaded CBZ files (Settings → Metadata → Write ComicInfo
  To: New Downloads, All Imports or Never).
- **PDF to CBZ.** Downloaded manga PDFs are converted to CBZ on import; an optional daily task
  converts the rest of the library (originals are kept in `/config/pdf-originals`).
- **Light-novel storage.** Ebooks can go to a Calibre library and audiobooks to an Audiobookshelf
  library instead of the series folder, with a Test button and health checks. Calibre can add a
  Kindle (AZW3) or Kobo (KEPUB) copy beside the EPUB.
- **Import Existing** registers the light novels you already have in Calibre and Audiobookshelf,
  in place.
- Audiobook tags are written additively: only title, album and series, so chapters and your own
  tags survive.
- Backups include your metadata pins.

### Interface

- UI in **French, German and Japanese** besides English (drafts, not yet reviewed by native
  speakers), including server messages: rejection reasons, queue warnings, task progress.
- Series and volume pages rebuilt around volumes, with per-volume covers and badges, and a
  phone-friendly layout.
- **New release notice.** System → Status shows a warning when a newer Mangarr release is out on
  GitHub, with a link to it. Nothing is downloaded or installed. Settings → General → Updates →
  **Check for New Releases** turns the check off.

### Privacy

- **No telemetry.** Readarr's crash reporting and analytics are removed, and Mangarr no longer
  contacts Readarr's servers.

### Import lists

- **MangaDex Follows** adds the series you follow on MangaDex.

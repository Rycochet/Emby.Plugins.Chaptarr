# Emby.Plugins.Chaptarr

An Emby plugin that gets the details of your audiobooks from your own
[Chaptarr](https://github.com/Chaptarr/chaptarr).

Books are matched on the path of the file. Chaptarr already knows which book
each file is, so there is no guessing by title.

## Before you start

- Emby and Chaptarr both need to see the same files. The folder can have a
  different name in each.
- Emby needs to be able to reach Chaptarr directly, and not through a login page.

## Installing

1. Build it (see below), and copy `Emby.Plugins.Chaptarr.dll` to the `plugins`
   folder in Emby's data folder.
2. Restart Emby.
3. Fill in the settings under **Plugins > Chaptarr**.
4. Edit your audiobook library. Turn on **Chaptarr** for artists, albums and
   audio, for both metadata and images, and turn the others off.
5. Refresh the library, replacing all metadata and images.

All three types are needed: the audio files are what gets matched, and the albums
and artists follow from those.

## Settings

| Setting | What it does |
|---|---|
| Chaptarr URL | Like `http://chaptarr:8789`. Add the URL base if you use one. |
| API key | From Settings > General in Chaptarr. Emby stores it as plain text. |
| Audiobooks folder in Emby / in Chaptarr | Only needed if the paths differ. Fill in both or neither. |
| Simplify book titles | Leaves out the subtitle, series part and "(Un)abridged". |
| Sort authors by last name | |
| Most genres to add | 0 for all of them. |

## Where things end up

| Chaptarr | Emby |
|---|---|
| Author | Artist and album artist |
| Book | Album. A book with a single file also gives that its title |
| Narrators | Composers |
| Series | The sort title of the album, and a collection if importing those is on in the library |

Emby has nowhere to put the publisher for these.

Narrators are left as they are in the tags when Chaptarr knows several for a book,
but not which one your copy has.

## Good to know

- Files that Chaptarr doesn't know keep the details from their tags, and are
  listed in Emby's log. Map them in Chaptarr, then refresh them in Emby. You can
  also identify them by hand in Emby, but Chaptarr wins for files that it knows.
- Emby puts files with the same album name and author together. Two different
  books that share both end up as one album.
- To update books that Emby already has, refresh them with "Replace all metadata".
  Searching for missing metadata lets the file tags replace the details from
  Chaptarr.
- While Chaptarr can't be reached, a refresh keeps the details that Emby has. The
  exception is a refresh that replaces images: Emby deletes those first, so they
  are gone until the next one that works.
- Artists that Emby already had, like from a music library, aren't updated by a
  scan. Refresh them by hand, replacing all metadata.

## Building

With the .NET 8 SDK:

    dotnet build src -c Release
    dotnet test tests

## Licence

[GPL-3.0](LICENSE). The rules for picking series, narrators and editions are the
same as in the Plex agent, Chaptarr.bundle.

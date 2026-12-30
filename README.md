# Emby.Plugins.Chaptarr

An Emby plugin that gets the details of your audiobooks and ebooks from your own
[Chaptarr](https://github.com/Chaptarr/chaptarr).

Books are matched on the path of the file. Chaptarr already knows which book
each file is, so there is no guessing by title, and your folders can be laid out in
any way that Chaptarr can handle.

This isn't an official Chaptarr plugin.

## Before you start

- Emby and Chaptarr both need to see the same files. The folder can have a
  different name in each.
- Emby needs to be able to reach Chaptarr directly, and not through a login page.

## Installing

1. Download `Emby.Plugins.Chaptarr.dll` from the
   [releases](https://github.com/Rycochet/Emby.Plugins.Chaptarr/releases), and copy it
   to the `plugins` folder in Emby's data folder.
2. Restart Emby.
3. Fill in the settings under **Plugins > Chaptarr**.
4. Edit your libraries. Turn on **Chaptarr** for both metadata and images, and turn the
   others off. For audiobooks that is for artists, albums and audio, and for ebooks it
   is for books.
5. Refresh the library, replacing all metadata and images.

All three types are needed for audiobooks: the audio files are what gets matched, and the albums
and artists follow from those.

## Settings

| Setting | What it does |
|---|---|
| Chaptarr URL | Like `http://chaptarr:8789`. Add the URL base if you use one. |
| API key | From Settings > General in Chaptarr. Emby stores it as plain text. |
| Books folder in Emby / in Chaptarr | Only needed if the paths differ. Fill in both or neither. With both audiobooks and ebooks, use the folder that they are both in. |
| Ignore unmatched audiobooks / ebooks | On by default. Leaves out the files that Chaptarr doesn't know, and folders with nothing else in them. |
| Simplify book titles | Leaves out the subtitle, series part and "(Un)abridged". |
| Sort authors by last name | |
| Only use common genres | Leaves out the names, places and reading lists that are often mixed in with the genres. The list is in `src/Genres.cs`. |
| Most genres to add | 0 for all of them. |
| Make collections for series | Off by default. Needs importing collections to be on in the library, which also has the minimum number of items. |
| Series to skip | One on each line. Refresh the books of a series after you take it off the list. |

## Where things end up

Audiobooks:

| Chaptarr | Emby |
|---|---|
| Author | Artist and album artist |
| Book | Album. A book with a single file also gives that its title |
| Narrators | Composers |
| Series | The main one is in the sort title of the album. All of them are collections, if importing those is on in the library |

Emby has nowhere to put the publisher for these.

Ebooks:

| Chaptarr | Emby |
|---|---|
| Author | Studio. Emby's books can't have people, so there are no pages for authors, but this can be clicked |
| Book | Book. If it has several files of the same type, then those keep their file names |
| Series | The main one is in the sort title. All of them are collections, shared with the audiobooks |

Narrators are left as they are in the tags when Chaptarr knows several for a book,
but not which one your copy has.

## Good to know

- Files that Chaptarr doesn't know aren't in Emby at all, unless you turn off ignoring
  them. They are added by the next library scan after they are matched. Nothing is left
  out while Chaptarr can't be reached, or if it knows none of the files in a library.
- If you do keep those, then audiobooks have the details from their tags. Ebooks only
  have their file name, as Emby doesn't read anything from those. They are also
  listed in Emby's log. Map them in Chaptarr, then refresh them in Emby. You can
  also identify them by hand in Emby, but Chaptarr wins for files that it knows.
- Emby puts files with the same album name and author together. Two different
  books that share both end up as one album.
- The details from Chaptarr also win over those in the files when you search for
  missing metadata. Lock a field in Emby to keep your own.
- Emby shows the folders of an ebook library as you have them. Its setting to hide the
  folders of single items doesn't work for books.
- The first load of a big ebook library can take many hours.
- The tags in the files are mostly the name and number of a series, so books from
  Chaptarr only get these: Abridged, Dramatized, Full Cast, Omnibus, Publisher's Pack
  and Unabridged. Ebooks only get Omnibus. Lock the tags in Emby to keep your own.
- Emby itself only makes a collection for a series if the library's minimum number of
  items is 1. For a higher one, turn on making collections in the plugin. That also
  adds a daily task, which you can run at any time from Emby's scheduled tasks. A
  collection that you delete comes back once its books are refreshed, unless you add
  its name to the series to skip. Emby also resets the sort titles of those
  books when you delete it, until they are refreshed. A series only needs enough
  books in one of the libraries, and then its collection has those of all of them.
- While Chaptarr can't be reached, a refresh keeps the details that Emby has. The
  exception is a refresh that replaces images: Emby deletes those first, so they
  are gone until the next one that works.
- Artists that Emby already had, like from a music library, aren't updated by a
  scan. Refresh them by hand, replacing all metadata.

## Building

With the .NET 8 SDK:

    dotnet build src -c Release
    dotnet test tests

## Contributing

Pull requests are welcome, including for an icon of its own instead of Chaptarr's.
They need to pass the build and tests, and be up to date with `master`.

Everything that is merged to `master` is released automatically, with the last number of
the version going up by one. The first two numbers come from
`src/Emby.Plugins.Chaptarr.csproj`. This stays below version 1 until Chaptarr has
reached it, but the versions are otherwise separate.

## Licence

[GPL-3.0](LICENSE). The rules for picking series, narrators and editions are the
same as in the Plex agent, Chaptarr.bundle. The icon is
[Chaptarr's own logo](https://github.com/Chaptarr/chaptarr/tree/develop/Logo), which is
also GPL-3.0.

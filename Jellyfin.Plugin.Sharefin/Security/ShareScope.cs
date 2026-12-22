using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Playlists;

namespace Jellyfin.Plugin.Sharefin.Security;

/// <summary>
/// Decides which library items a link gives access to: the shared item and its descendants.
/// </summary>
public static class ShareScope
{
    /// <summary>
    /// Whether an item kind can be shared.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <returns>True for movies, series, seasons, episodes and containers.</returns>
    public static bool IsShareable(BaseItem item) => item is Movie or Series or Season or Episode || IsContainer(item);

    /// <summary>
    /// Whether an item is a collection, playlist, folder or library: the page lists what it holds.
    /// Checked by kind, because the server root and other internal folders also derive from <see cref="Folder"/>.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <returns>True for a container.</returns>
    public static bool IsContainer(BaseItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item is Folder && item.GetBaseItemKind() is BaseItemKind.BoxSet or BaseItemKind.Playlist or BaseItemKind.Folder or BaseItemKind.CollectionFolder;
    }

    /// <summary>
    /// Whether <paramref name="item"/> is <paramref name="root"/> or one of its descendants.
    /// Uses SeriesId/SeasonId rather than the folder tree, so episodes in virtual seasons
    /// (whose parent folder is the series) are handled.
    /// </summary>
    /// <param name="root">The shared item.</param>
    /// <param name="item">The requested item.</param>
    /// <returns>True when access is allowed.</returns>
    public static bool Contains(BaseItem root, BaseItem item)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(item);
        if (item.Id.Equals(root.Id))
        {
            return true;
        }

        return root switch
        {
            Series => (item is Season season && season.SeriesId.Equals(root.Id))
                || (item is Episode episode && episode.SeriesId.Equals(root.Id)),
            Season => item is Episode e && e.SeasonId.Equals(root.Id),
            Folder folder when IsContainer(folder) => Holds(folder, Ancestry(item), []),
            _ => false,
        };
    }

    /// <summary>The item's id and those of everything it sits in: season, series, folders.</summary>
    private static HashSet<Guid> Ancestry(BaseItem item)
    {
        HashSet<Guid> ids = [item.Id, .. item.GetParents().Select(p => p.Id)];
        switch (item)
        {
            case Season season:
                ids.Add(season.SeriesId);
                break;
            case Episode episode:
                ids.Add(episode.SeriesId);
                ids.Add(episode.SeasonId);
                break;
        }

        ids.Remove(Guid.Empty); // an unset id must never match a broken link
        return ids;
    }

    /// <summary>
    /// Whether the folder has the item in its tree, or links to it (or to its series, season or folder),
    /// directly or through a collection it holds.
    /// </summary>
    private static bool Holds(Folder folder, HashSet<Guid> ancestry, HashSet<Guid> seen)
    {
        if (!seen.Add(folder.Id))
        {
            return false; // collections can link to each other
        }

        return ancestry.Contains(folder.Id)
            || (folder is CollectionFolder library && library.PhysicalFolderIds.Any(ancestry.Contains)) // items sit in the library's folders, not in the library
            || ancestry.Any(folder.ContainsLinkedChildByItemId)
            || Sets(folder).Any(set => Holds(set, ancestry, seen));
    }

    /// <summary>The collections and playlists right inside the folder, read by id: the instances in Folder.Children can keep links since removed.</summary>
    private static IEnumerable<Folder> Sets(Folder folder) => folder.LinkedChildren.Select(l => l.ItemId ?? Guid.Empty)
        .Concat(folder.Children.Where(c => c is BoxSet or Playlist).Select(c => c.Id))
        .Where(id => !id.Equals(Guid.Empty))
        .Select(id => BaseItem.LibraryManager.GetItemById(id))
        .Where(i => i is BoxSet or Playlist)
        .OfType<Folder>();
}

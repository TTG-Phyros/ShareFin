using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Jellyfin.Plugin.Sharefin.Configuration;
using Jellyfin.Plugin.Sharefin.Content;
using Jellyfin.Plugin.Sharefin.Security;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Playlists;
using Xunit;

namespace Jellyfin.Plugin.Sharefin.Tests;

/// <summary>
/// Links on collections, playlists, folders and libraries: what they give access to, and what they list.
/// </summary>
public sealed class ContainerTests
{
    private readonly Folder _disk; // the library's folder on disk: its items sit in it, not in the library
    private readonly CollectionFolder _library;
    private readonly Folder _folder;
    private readonly Movie _movie;
    private readonly Movie _outside;
    private readonly Series _series;
    private readonly Season _season;
    private readonly Episode _episode;

    public ContainerTests()
    {
        BaseItem.LibraryManager = Library.Manager; // where Jellyfin's entities look their parents and links up
        _disk = Add(new Folder());
        _library = Add(new CollectionFolder { PhysicalFolderIds = [_disk.Id] });
        _folder = Add(new Folder { ParentId = _disk.Id });
        _movie = Add(new Movie { ParentId = _folder.Id });
        _outside = Add(new Movie { ParentId = _disk.Id });
        _series = Add(new Series { ParentId = _folder.Id });
        _season = Add(new Season { ParentId = _series.Id, SeriesId = _series.Id });
        _episode = Add(new Episode { ParentId = _series.Id, SeriesId = _series.Id, SeasonId = _season.Id });
        _disk.Children = [_folder, _outside];
        _folder.Children = [_movie, _series];
    }

    [Fact]
    public void FolderGivesItsWholeTreeAndNothingAround()
    {
        Assert.All(new BaseItem[] { _folder, _movie, _series, _season, _episode }, i => Assert.True(ShareScope.Contains(_folder, i)));
        Assert.All(new BaseItem[] { _outside, _disk, _library }, i => Assert.False(ShareScope.Contains(_folder, i)));
    }

    [Fact]
    public void LibraryGivesWhatItsFoldersHold()
    {
        Assert.All(new BaseItem[] { _folder, _movie, _outside, _episode }, i => Assert.True(ShareScope.Contains(_library, i)));
        Assert.False(ShareScope.Contains(_library, Add(new Movie { ParentId = Add(new Folder()).Id })));
    }

    [Fact]
    public void CollectionGivesItsMoviesAndWholeSeriesButNotTheirFolder()
    {
        var saga = Set(_movie, _series);
        Assert.All(new BaseItem[] { saga, _movie, _series, _season, _episode }, i => Assert.True(ShareScope.Contains(saga, i)));
        Assert.All(new BaseItem[] { _outside, _folder, _disk, _library }, i => Assert.False(ShareScope.Contains(saga, i)));
    }

    [Fact]
    public void EpisodeInAPlaylistDoesNotGiveItsSeries()
    {
        var playlist = Add(new Playlist { LinkedChildren = [LinkedChild.Create(_episode)] });
        Assert.True(ShareScope.Contains(playlist, _episode));
        Assert.All(new BaseItem[] { _series, _season }, i => Assert.False(ShareScope.Contains(playlist, i)));
    }

    [Fact]
    public void MovieRemovedFromACollectionIsNoLongerShared()
    {
        var saga = Set(_movie);
        saga.LinkedChildren = [];
        Assert.False(ShareScope.Contains(saga, _movie));
    }

    [Fact]
    public void NestedCollectionsAreFollowedEvenInALoop()
    {
        var inner = Set(_movie);
        var outer = Set(inner);
        inner.LinkedChildren = [.. inner.LinkedChildren, LinkedChild.Create(outer)];
        Assert.True(ShareScope.Contains(outer, _movie));
        Assert.False(ShareScope.Contains(outer, _outside));

        var stale = new BoxSet { Id = inner.Id, LinkedChildren = [LinkedChild.Create(_outside)] };
        var collections = Add(new Folder { Children = [stale] });
        Assert.True(ShareScope.Contains(collections, _movie));
        Assert.False(ShareScope.Contains(collections, _outside)); // the current links count, not a cached copy's
    }

    [Fact]
    public void BrokenLinkDoesNotMatchAnEpisodeWithoutSeason()
    {
        var saga = Add(new BoxSet { LinkedChildren = [new LinkedChild { ItemId = Guid.Empty }] });
        Assert.False(ShareScope.Contains(saga, Add(new Episode())));
    }

    [Fact]
    public void OnlyKnownContainersCanBeShared()
    {
        Assert.All(new BaseItem[] { new BoxSet(), new Playlist(), new Folder(), new CollectionFolder(), _series, _movie }, i => Assert.True(ShareScope.IsShareable(i)));
        Assert.All(new BaseItem[] { new AggregateFolder(), new UserRootFolder(), new UserView(), new MusicAlbum() }, i => Assert.False(ShareScope.IsShareable(i)));
    }

    [Fact]
    public void ListsPlayableAndOpenableItemsInOrder()
    {
        var other = Add(new Movie { PrimaryVersionId = _movie.Id });
        var missing = Add(new Episode { IsVirtualItem = true });
        var playlist = Add(new Playlist { LinkedChildren = [.. new BaseItem[] { _series, Add(new Audio()), _movie, other, missing, _movie }.Select(LinkedChild.Create)] });
        var content = new ShareContent(Library.Manager, null!, null!, null!, null!, () => new PluginConfiguration());

        Assert.Equal([_series, _movie], content.ChildrenOf(playlist));
    }

    private static BoxSet Set(params BaseItem[] items) => Add(new BoxSet { LinkedChildren = [.. items.Select(LinkedChild.Create)] });

    private static T Add<T>(T item)
        where T : BaseItem
    {
        item.Id = Guid.NewGuid();
        Library.Items[item.Id] = item;
        return item;
    }

    /// <summary>The two lookups the entities need, out of an interface of a hundred members.</summary>
    public class Library : DispatchProxy
    {
        public static ILibraryManager Manager { get; } = Create<ILibraryManager, Library>();

        internal static Dictionary<Guid, BaseItem> Items { get; } = [];

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => (targetMethod!.Name, args![0]) switch
        {
            ("GetItemById", Guid id) => Items.GetValueOrDefault(id),
            ("GetItemList", InternalItemsQuery query) => query.ItemIds.Select(id => Items[id]).ToList(),
            _ => throw new NotSupportedException(targetMethod.Name),
        };
    }
}

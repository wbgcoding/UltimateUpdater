using UltimateUpdater.Models;

namespace UltimateUpdater.Tests;

public partial class MainViewModelTests
{
    [Fact]
    public void The_ignore_list_names_come_from_rows_and_their_children()
    {
        WpfHarness.OnUiThread(() =>
        {
            var viewModel = Create();
            viewModel.Updates.AddRange(
            [
                new UpdateRowViewModel(Item("eslint", "ESLint", "npm")),
                new UpdateRowViewModel(new UpdateItem
                {
                    Id = "steam", SourceId = "steam", Category = UpdateCategory.Games, Name = "Steam",
                    Children =
                    [
                        new UpdateItem { Id = "game-a", SourceId = "steam", Category = UpdateCategory.Games, Name = "Game A" },
                    ],
                }),
            ]);

            var names = viewModel.IgnoredPackageNames();

            Assert.Equal("ESLint", names["npm:eslint"]);
            Assert.Equal("Steam", names["steam:steam"]);
            Assert.Equal("Game A", names["steam:game-a"]);
        });
    }

    [Fact]
    public void Removing_an_entry_in_the_ignore_list_brings_the_row_back_at_once()
    {
        WpfHarness.OnUiThread(() =>
        {
            var viewModel = Create();
            var row = new UpdateRowViewModel(Item("eslint", "ESLint", "npm"));
            viewModel.Updates.Add(row);
            ((IRowActions)viewModel).IgnoreAllVersions(row);
            Assert.DoesNotContain(row, viewModel.UpdatesView.Cast<UpdateRowViewModel>());

            var ignoreList = viewModel.CreateSettingsViewModel().CreateIgnoreListViewModel();
            var entry = Assert.Single(ignoreList.Entries);
            Assert.Equal("ESLint", entry.Name);

            entry.RemoveCommand.Execute(null);

            Assert.False(row.IsIgnored);
            Assert.Contains(row, viewModel.UpdatesView.Cast<UpdateRowViewModel>());
        });
    }

    [Fact]
    public void The_main_window_list_works_like_the_settings_one_until_it_is_released()
    {
        WpfHarness.OnUiThread(() =>
        {
            var viewModel = Create();
            var row = new UpdateRowViewModel(Item("eslint", "ESLint", "npm"));
            viewModel.Updates.Add(row);
            ((IRowActions)viewModel).IgnoreAllVersions(row);

            var ignoreList = viewModel.CreateMainIgnoreList();
            var entry = Assert.Single(ignoreList.Entries);
            Assert.Equal("ESLint", entry.Name);

            // A removal in the list reaches the table at once.
            entry.RemoveCommand.Execute(null);
            Assert.False(row.IsIgnored);

            // An ignore made in the table reaches the open list.
            viewModel.IgnoreCommand.Execute(row);
            Assert.Single(ignoreList.Entries);

            // Once the window closed, the list is no longer fed.
            viewModel.ReleaseMainIgnoreList(ignoreList);
            viewModel.IgnoreCommand.Execute(row);
            Assert.Single(ignoreList.Entries);
        });
    }

    [Fact]
    public void Ignoring_in_the_table_updates_an_open_ignore_list_at_once()
    {
        WpfHarness.OnUiThread(() =>
        {
            var viewModel = Create();
            var row = new UpdateRowViewModel(Item("eslint", "ESLint", "npm"));
            viewModel.Updates.Add(row);

            var ignoreList = viewModel.CreateSettingsViewModel().CreateIgnoreListViewModel();
            Assert.Empty(ignoreList.Entries);

            ((IRowActions)viewModel).IgnoreAllVersions(row);
            Assert.Single(ignoreList.Entries);

            viewModel.IgnoreCommand.Execute(row);
            Assert.Empty(ignoreList.Entries);

            viewModel.IgnoreCommand.Execute(row);
            Assert.Single(ignoreList.Entries);
        });
    }
}

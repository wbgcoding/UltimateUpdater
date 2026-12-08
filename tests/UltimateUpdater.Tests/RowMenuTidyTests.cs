using System.Windows;
using System.Windows.Controls;
using UltimateUpdater.Views.Main;
using MenuItem = System.Windows.Controls.MenuItem;

namespace UltimateUpdater.Tests;

public class RowMenuTidyTests
{
    /// <summary>WPF elements want an STA thread; no window or application is needed for plain menu items.</summary>
    private static void OnSta(Action body)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                body();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
            throw new InvalidOperationException("menu test failed", failure);
    }

    [Fact]
    public void Empty_submenu_is_hidden()
    {
        OnSta(() =>
        {
            var menu = new ContextMenu();
            var hiddenChild = new MenuItem { Header = "a", Visibility = Visibility.Collapsed };
            var more = new MenuItem { Header = "More" };
            more.Items.Add(hiddenChild);
            var separator = new Separator();
            menu.Items.Add(new MenuItem { Header = "Start" });
            menu.Items.Add(separator);
            menu.Items.Add(more);

            RowMenuTidy.Tidy(menu);

            Assert.Equal(Visibility.Collapsed, more.Visibility);
            Assert.Equal(Visibility.Collapsed, separator.Visibility);

            hiddenChild.Visibility = Visibility.Visible;
            RowMenuTidy.Tidy(menu);

            Assert.Equal(Visibility.Visible, more.Visibility);
            Assert.Equal(Visibility.Visible, separator.Visibility);
        });
    }

    [Fact]
    public void A_nested_submenu_with_only_hidden_children_hides_and_empties_its_parent()
    {
        OnSta(() =>
        {
            var menu = new ContextMenu();
            var outer = new MenuItem { Header = "Outer" };
            var inner = new MenuItem { Header = "Inner" };
            inner.Items.Add(new MenuItem { Header = "x", Visibility = Visibility.Collapsed });
            outer.Items.Add(inner);
            menu.Items.Add(outer);

            RowMenuTidy.Tidy(menu);

            Assert.Equal(Visibility.Collapsed, inner.Visibility);
            Assert.Equal(Visibility.Collapsed, outer.Visibility);
        });
    }
}

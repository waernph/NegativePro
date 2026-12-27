using System;
using System.Collections.Generic;
using Avalonia;
using NegativePro.App.Services;
using NegativePro.Core.IO;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using NegativePro.App.ViewModels;
using NegativePro.App.Views;

namespace NegativePro.App;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow();
            var shell = new ShellViewModel(window);
            window.DataContext = shell;
            desktop.MainWindow = window;

            // Command line: [--catalog <folder>] [--photo] [files to import, e.g. from "Open with…"]
            // --catalog is the negatives' catalog; --photo opens the Foto workspace (and imports the files there).
            var args = desktop.Args ?? [];
            string? catalogArg = null;
            bool photoArg = false;
            var files = new List<string>();
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--catalog" && i + 1 < args.Length) catalogArg = args[++i];
                else if (args[i] == "--photo") photoArg = true;
                else files.Add(args[i]);
            }

            var prefs = AppPreferences.Load();
            foreach (var vm in new[] { shell.Negative, shell.Photo })
            {
                if (prefs.ThumbnailHeight is { } thumbHeight) vm.ThumbnailHeight = thumbHeight;
                if (prefs.ScopeIndex is { } scope) vm.ScopeIndex = Math.Clamp(scope, 0, 2);
                vm.LoadLayout(prefs);
            }

            var negativeFolder = catalogArg ?? prefs.CatalogFolder ?? Catalog.DefaultFolder;
            OpenOrFallBack(shell.Negative, negativeFolder, Catalog.DefaultFolder);
            OpenOrFallBack(shell.Photo, prefs.PhotoCatalogFolder ?? Catalog.DefaultPhotoFolder, Catalog.DefaultPhotoFolder);

            bool changed = false;
            if (catalogArg is null && shell.Negative.CatalogFolder != prefs.CatalogFolder)
            {
                prefs.CatalogFolder = shell.Negative.CatalogFolder;
                changed = true;
            }
            if (shell.Photo.CatalogFolder != prefs.PhotoCatalogFolder)
            {
                prefs.PhotoCatalogFolder = shell.Photo.CatalogFolder;
                changed = true;
            }
            if (changed) prefs.Save();

            shell.ActiveWorkspace = photoArg || prefs.Workspace == nameof(Workspace.Photo) ? Workspace.Photo : Workspace.Negative;
            if (files.Count > 0) shell.Active.AddFiles(files);
        }

        base.OnFrameworkInitializationCompleted();
    }

    private static void OpenOrFallBack(MainViewModel vm, string folder, string fallback)
    {
        // e.g. the remembered catalog was on a removed drive
        if (!vm.OpenCatalog(folder) && folder != fallback) vm.OpenCatalog(fallback);
    }
}

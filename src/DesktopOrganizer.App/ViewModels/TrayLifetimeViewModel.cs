namespace DesktopOrganizer.App.ViewModels;

/// <summary>Window lifetime policy, independent of native callbacks and WPF events.</summary>
public sealed class TrayLifetimeViewModel(Action show, Action hide, Func<Task> prepareExit, Action shutdown, Action<Exception> reportError)
{
    public bool IsExiting { get; private set; }
    public bool IsPreparingExit { get; private set; }
    public bool CanOpen => !IsExiting && !IsPreparingExit;
    public void Open() { if (CanOpen) show(); }
    public bool RequestWindowClose()
    {
        if (IsExiting) return true;
        if (!IsPreparingExit) hide();
        return false;
    }
    public async Task ExitAsync()
    {
        if (IsExiting || IsPreparingExit) return;
        IsPreparingExit = true;
        try
        {
            await prepareExit();
            IsExiting = true;
            shutdown();
        }
        catch (Exception error) { IsPreparingExit = false; Open(); reportError(error); }
        finally { IsPreparingExit = false; }
    }
    public async Task<bool> ExitForUpdateAsync(Func<Task<bool>> prepareUpdateExit)
    {
        if (IsExiting || IsPreparingExit) return false;
        IsPreparingExit = true;
        try
        {
            var armed = await prepareUpdateExit();
            IsExiting = true;
            shutdown();
            return armed;
        }
        catch (Exception error) { IsPreparingExit = false; Open(); reportError(error); return false; }
        finally { IsPreparingExit = false; }
    }
    // Windows session termination must bypass hide-on-close, even before tray startup.
    public void AllowSessionExit() => IsExiting = true;
}

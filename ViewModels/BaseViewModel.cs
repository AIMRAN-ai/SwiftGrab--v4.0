using CommunityToolkit.Mvvm.ComponentModel;

namespace SwiftGrab.ViewModels
{
    /// <summary>
    /// Base class for all ViewModels. Inherits from <see cref="ObservableObject"/> (CommunityToolkit.Mvvm)
    /// which provides <see cref="ObservableObject.SetProperty{T}"/> and
    /// <see cref="ObservableObject.OnPropertyChanged"/> out of the box.
    /// </summary>
    public abstract class BaseViewModel : ObservableObject
    {
    }
}

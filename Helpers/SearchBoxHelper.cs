using System;
using System.Windows.Controls;
using System.Windows.Input;

namespace SteamPluginManager.Helpers
{
    public static class SearchBoxHelper
    {
        public static ICommand ClearCommand { get; } = new ClearTextCommand();

        private sealed class ClearTextCommand : ICommand
        {
            public event EventHandler? CanExecuteChanged { add { } remove { } }

            public bool CanExecute(object? parameter) => true;

            public void Execute(object? parameter)
            {
                if (parameter is TextBox textBox)
                {
                    textBox.Clear();
                    textBox.Focus();
                }
            }
        }
    }
}

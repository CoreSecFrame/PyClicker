using System.Windows.Forms;

namespace PyClickerRecorder.Workflow
{
    public partial class WorkflowEngine
    {
        private async Task<string> GetClipboardTextAsync()
        {
            string clipboardText = "";

            try
            {
                // Try direct access first (if we're already on UI thread)
                if (System.Windows.Forms.Application.OpenForms.Count > 0)
                {
                    var mainForm = System.Windows.Forms.Application.OpenForms[0];
                    if (mainForm.InvokeRequired)
                    {
                        // Invoke on UI thread
                        clipboardText = (string)mainForm.Invoke(new Func<string>(() =>
                        {
                            try
                            {
                                if (Clipboard.ContainsText())
                                {
                                    return Clipboard.GetText();
                                }
                            }
                            catch (Exception ex)
                            {
                                System.Diagnostics.Debug.WriteLine($"Clipboard access error (UI thread): {ex.Message}");
                            }
                            return "";
                        }));
                    }
                    else
                    {
                        // We're already on UI thread
                        if (Clipboard.ContainsText())
                        {
                            clipboardText = Clipboard.GetText();
                        }
                    }
                }
                else
                {
                    // Fallback to Task.Run if no forms available
                    clipboardText = await Task.Run(() =>
                    {
                        try
                        {
                            if (Clipboard.ContainsText())
                            {
                                return Clipboard.GetText();
                            }
                        }
                        catch (Exception ex)
                        {
                            System.Diagnostics.Debug.WriteLine($"Clipboard access error (background thread): {ex.Message}");
                        }
                        return "";
                    });
                }

                System.Diagnostics.Debug.WriteLine($"Clipboard retrieved successfully: '{clipboardText}'");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"GetClipboardTextAsync error: {ex.Message}");
                clipboardText = "";
            }

            return clipboardText;
        }

        private string? GetActiveWindowTitle()
        {
            try
            {
                var activeWindow = NativeMethods.GetForegroundWindow();
                if (activeWindow != IntPtr.Zero)
                {
                    return NativeMethods.GetWindowText(activeWindow);
                }
            }
            catch
            {
                // Window title access can fail
            }
            return null;
        }
    }
}

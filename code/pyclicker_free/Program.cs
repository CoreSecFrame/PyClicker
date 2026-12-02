namespace PyClickerRecorder
{
    internal static class Program
    {
        /// <summary>
        ///  The main entry point for the application.
        /// </summary>
        [STAThread]
        static void Main(string[] args)
        {
            if (args is ["--version"])
            {
                Console.WriteLine(typeof(Program).Assembly.GetName().Version?.ToString(3));
                return;
            }
            ApplicationConfiguration.Initialize();
            Application.Run(new MainForm());
        }
    }
}

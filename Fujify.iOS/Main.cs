using Fujify.Services;
using UIKit;

namespace Fujify.iOS;

public class Application
{
    static void Main(string[] args)
    {
        if (NativeSelfTest.IsRequested(args))
        {
            Environment.Exit(NativeSelfTest.Run(Console.Out));
        }

        UIApplication.Main(args, null, typeof(AppDelegate));
    }
}

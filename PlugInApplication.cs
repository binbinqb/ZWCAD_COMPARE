using ZwSoft.ZwCAD.Runtime;
using ZwSoft.ZwCAD.ApplicationServices;

[assembly: ExtensionApplication(typeof(DxfDiffPlugin.PlugInApplication))]

namespace DxfDiffPlugin
{
    public class PlugInApplication : IExtensionApplication
    {
        public void Initialize()
        {
            Application.DocumentManager.DocumentToBeDestroyed += OnDocumentClosing;
        }

        public void Terminate()
        {
            Application.DocumentManager.DocumentToBeDestroyed -= OnDocumentClosing;
            DiffSession.ClearAll();
        }

        private static void OnDocumentClosing(object sender, DocumentCollectionEventArgs e)
        {
            DiffSession.Forget(e.Document);
        }
    }
}

using D5Monitor.Core;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;

namespace D5Monitor.UiTests;

internal static partial class Program
{
    static void ImportChecks(MainWindow owner)
    {
        const string column = "render01@example.invalid\r\nrender02@example.invalid\r\nrender03@example.invalid\r\n";
        var directory = new DirectoryWindow(owner,AccountList.Empty,[],false,profile: Profile.New());
        Show(directory);
        Shot(directory,"directory-blank");
        var import = new MailImportWindow(directory,AccountList.Empty,[]);
        Show(import);
        var box = Tree(import).OfType<TextBox>().Single(x=>AutomationProperties.GetAutomationId(x)=="MailInput");
        static DataObjectPastingEventArgs Paste(TextBox field, string text)
        {
            // Exercise the real validation handler with synthetic plain text, leaving
            // the Windows clipboard and any spreadsheet completely untouched.
            var args = new DataObjectPastingEventArgs(new DataObject(DataFormats.UnicodeText,text),false,DataFormats.UnicodeText)
                { RoutedEvent = DataObject.PastingEvent };
            field.RaiseEvent(args);
            return args;
        }
        True(!box.IsUndoEnabled && !box.AllowDrop && box.AcceptsReturn, "Multiline import does not keep an undo history or accept file drops");
        var blocked = Paste(box,"render01@example.invalid\tFICT_PASSWORD\r\n");
        True(blocked.CommandCancelled && box.Text.Length==0 &&
            Tree(import).OfType<TextBlock>().All(x => !x.Text.Contains("FICT_")), "Extra Excel columns rejected before reaching the editor");
        Shot(import,"mail-blocked");
        var valid = Paste(box,column);
        True(!valid.CommandCancelled && valid.FormatToApply == DataFormats.UnicodeText,
            "A single Excel text column is accepted without reading extra clipboard formats");
        box.Text = (string)valid.DataObject.GetData(DataFormats.UnicodeText);
        True(box.ToolTip == null, "Typed addresses do not become a tooltip");
        Shot(import,"mail-input",true);
        True(Tree(import).OfType<Button>().Count(b => AutomationProperties.GetAutomationId(b)=="AddAddresses" &&
            b.IsVisible && b.IsEnabled && b.Content as string == "Добавить") == 1, "The input has a direct Add action");
        box.Text = column + "bad row";
        Press(import,"AddAddresses");
        True(import.Result == null && Tree(import).OfType<TextBlock>().Any(x => x.Text.Contains("Строка 4.")),
            "A bad row reports its number and blocks partial import");
        import.Close();
        True(box.Text.Length==0 && directory.Result.Accounts.Count==0,"Cancelling leaves no staged accounts or editor text");
        Exception? failed = null;
        _ = Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            var dialog = Application.Current.Windows.OfType<MailImportWindow>().Single(w => w.IsVisible);
            try
            {
                var input = Tree(dialog).OfType<TextBox>().Single();
                input.Text = column + "RENDER02@example.invalid";
                Press(dialog, "AddAddresses");
                if (dialog.IsVisible) throw new Exception("Import requires another click");
            }
            catch(Exception e) { failed=e; dialog.Close(); }
        });
        Press(directory,"ImportEmails");
        if(failed != null) throw failed;
        True(directory.Result.Accounts.Count==3 && directory.Result.Accounts.All(x=>MailCatalog.IsMailKey(x.Key)),
            "Confirming an import adds each unique entry once in the open catalog");
        True(Tree(directory).OfType<Button>().Any(b=>AutomationProperties.GetAutomationId(b)=="ExportTeam" && b.IsVisible),
            "Optional portable team list is available for imported records");
        Shot(directory,"directory-imported",true);
        var duplicate = new MailImportWindow(directory, directory.Result, []);
        Show(duplicate);
        Tree(duplicate).OfType<TextBox>().Single().Text = column;
        Press(duplicate, "AddAddresses");
        True(duplicate.Result == null && Tree(duplicate).OfType<TextBlock>().Any(x => x.Text.Contains("уже есть")),
            "An unchanged list is reported in place without another dialog");
        duplicate.Close();
        var selected=Tree(directory).OfType<ListBox>().Single();
        selected.SelectedIndex=0;
        var nameBox=Tree(directory).OfType<TextBox>().Single(x=>AutomationProperties.GetName(x)=="Название аккаунта");
        nameBox.Text="Архвиз";
        var original=directory.Result.Accounts[0].Key;
        selected.SelectedIndex=1; Pump();
        True(directory.Result.Accounts[0].Key==original && directory.Result.Accounts[0].Name=="Архвиз" &&
            !Tree(directory).OfType<TextBox>().Any(x=>x.IsVisible && x.Text==original),"Renaming an imported entry preserves its hidden team code");
        Press(directory, "RemovePending");
        True(directory.Result.Accounts.Count == 2 && !directory.Result.Accounts.Any(a => a.Name == "render02"),
            "A typo can be removed before its first confirmed login");
        var locked=new DirectoryWindow(owner,directory.Result,[],true);
        Show(locked);
        True(!Tree(locked).OfType<Button>().Any(x=>AutomationProperties.GetAutomationId(x)=="ImportEmails" && x.IsVisible),
            "Read-only and demo lists never offer a write action");
        locked.Close();
        directory.Close();
    }
}

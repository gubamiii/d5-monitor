using D5Monitor.Core;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Frame = D5Monitor.Core.Frame;

namespace D5Monitor.UiTests;

internal static partial class Program
{
    static void TeamChecks(MainWindow owner)
    {
        const string root = @"C:\Studio\Monitor";
        const string folder = @"C:\Studio\D5 Team";
        string pointer = Path.Combine(root,"test.pointer.json");
        var fresh=Profile.New(Mode.Shared);
        var options=new Candidates([@"C:\Studio\D5 Render\d5_launcher.exe", @"C:\Studio\d5_immerse.exe"],
            [@"C:\Studio\D5Launcher.exe"], [@"C:\Studio\D5Config\main\logs",@"C:\Studio\Saved\Logs"],[]);
        True(Wizard.SuggestSources(fresh,options) && fresh.Logs.SequenceEqual([options.Logs[0]]) &&
            fresh.Render==options.Render[0] && fresh.Launcher=="","Only an unambiguous D5 editor and service log path are suggested");
        True(!Wizard.SuggestSources(fresh,options) &&
            !Wizard.SuggestSources(Profile.New(),options with { Logs=[..options.Logs, @"C:\Studio\D5Config\second\logs"] }),
            "Existing choices and multiple log locations require explicit selection");
        True(Picker.DialogStart(@"\\example.invalid\team",false)==Path.GetPathRoot(Environment.SystemDirectory) &&
            Picker.DialogStart(root,true)==Path.GetPathRoot(Environment.SystemDirectory),
            "The Windows picker never starts at a network or imported path");
        var system=Picker.FolderDialog(Path.GetPathRoot(Environment.SystemDirectory)!,"Тестовая папка");
        True(!system.AddToRecent && !system.Multiselect && !system.DereferenceLinks, "Explorer opens as a single-folder chooser without adding to Recent");
        var profile = Profile.New();
        profile.Employee="Вера"; profile.PC="Студия 03";
        profile.Expected=[new(profile.Installation,profile.PC)];
        profile.Root=root;
        profile.Render=@"C:\Studio\D5 Render\d5_launcher.exe";
        profile.Logs=[@"C:\Studio\D5Config\source\logs"];
        var catalog=MailCatalog.Prepare(AccountList.Empty,"render01@example.invalid\nrender02@example.invalid").Result;
        var current=new Loaded(profile,catalog,profile.ConfigFile,null);
        var wizard=new Wizard(pointer,(_,_,_)=>throw new Exception("Unexpected save"),current);
        Show(wizard);
        Press(wizard,"ModeShared");
        wizard.Draft.Root=root;
        Press(wizard,"Next");
        True(wizard.Step==2 && wizard.Draft.Team==TeamMode.Auto,"Selecting a shared folder defaults to automatic discovery");
        True(wizard.Draft.Logs.SequenceEqual(profile.Logs) && wizard.Draft.Render==profile.Render,
            "Users with D5 configured go directly to the team page without changing sources");
        Press(wizard,"Back");
        True(wizard.Step==1,"Back still edits the local sources");
        Press(wizard,"Next");
        var shared=Tree(wizard).OfType<TextBox>().Single(b=>AutomationProperties.GetAutomationId(b)=="ExchangePath");
        True(shared.IsVisible && shared.ActualWidth>160,"The team folder is editable without expanding advanced settings");
        True(shared.Text=="" && Tree(wizard).OfType<TextBox>().Count(b=>b.IsVisible && !b.IsReadOnly)==3,
            "Only the folder, employee and PC fields are shown. No misleading local default path");
        Shot(wizard,"team-new",true);
        Press(wizard,"Next");
        True(wizard.Step==2 && Tree(wizard).OfType<TextBlock>().Any(x=>x.Text.Contains("Выберите общую папку")),
            "The user must select or type a folder before continuing");
        var choice=Tree(wizard).OfType<ComboBox>().Single();
        True(choice.Items.Count==3 && !choice.IsEditable,"One role selector holds all three sharing modes");
        void Choose(TeamMode mode)
        {
            choice.SelectedItem=choice.Items.Cast<ComboBoxItem>().Single(i=>Equals(i.Tag,mode));
            Pump();
        }
        shared.Text=folder;
        True(wizard.Draft.Dir(Place.Exchange)==folder,"The visible path configures the same status and team directory");
        True(!Tree(wizard).OfType<TextBlock>().Any(x=>x.Text.Contains("Выберите общую папку через")),
            "The empty-folder warning clears when corrected");
        var actions=Tree(wizard).OfType<Button>().Single(b=>AutomationProperties.GetAutomationId(b)=="ExchangeActions");
        True(actions.ContextMenu.Items.OfType<MenuItem>().Select(item=>item.Header).SequenceEqual(
            ["Проверить запись","Открыть в Проводнике","Вернуть папку Status на этом ПК"]),
            "Folder tools remain available through one menu");
        Shot(wizard,"team-auto",true);
        Choose(TeamMode.Publish);
        True(wizard.Draft.Team==TeamMode.Publish && Tree(wizard).OfType<TextBlock>().Any(x=>x.Text.Contains("для команды — 2", StringComparison.OrdinalIgnoreCase)),
            "A new publisher previews the number of addresses from the local list");
        True(wizard.Draft.Expected.Single().Name==profile.PC,"The selected PC name is kept on the team roster");
        // Text only. No shell browser, validation, network access or save for this illustration.
        shared.Text=@"\\STUDIO\Shared\D5 Monitor";
        Shot(wizard,"team-setup",true);
        shared.Text=folder;
        Shot(wizard,"team-publish",true);
        wizard.Width=650; Shot(wizard,"team-publish-narrow",true);
        Choose(TeamMode.Personal);
        True(wizard.Draft.Team==TeamMode.Personal,"Status-only exchange remains available");
        Choose(TeamMode.Auto);
        var extra=Tree(wizard).OfType<Expander>().Single(x=>AutomationProperties.GetAutomationId(x)=="StorageOptions");
        extra.IsExpanded=true; Pump();
        True(Tree(wizard).OfType<TextBox>().Any(b=>b.IsVisible && AutomationProperties.GetAutomationId(b)=="DataRoot"),
            "Optional data root remains editable");
        Shot(wizard,"team-storage",true);
        extra.IsExpanded=false; Pump();
        Choose(TeamMode.Publish);
        Press(wizard,"Next");
        True(wizard.Step==3,"Review opens with a valid local test folder");
        Shot(wizard,"team-review",true);
        wizard.Close();

        var p=profile.Copy(); p.Mode=Mode.Shared; p.Overrides[Place.Exchange]=folder;
        p.Team=TeamMode.Publish;
        var creation=new Plan(p,pointer,[p.Dir(Place.Profile),p.Dir(Place.State),p.Dir(Place.Exchange),@"C:\Export"],
            null,catalog,true,false,null,null);
        string summary=Wizard.CreationSummary(creation);
        True(summary.Contains(root) && summary.Contains(folder) && summary.Contains(@"C:\Export") &&
            !summary.Contains(p.Dir(Place.Profile)) && !summary.Contains(p.Dir(Place.State)),
            "The creation prompt groups private subfolders but always shows the share and external destinations");
        var sharedProfile=new Loaded(p,catalog,p.ConfigFile,null);
        var change=new Wizard(pointer,(_,_,_)=>throw new Exception("Unexpected save"),sharedProfile,startPage:2);
        Show(change);
        var move=Tree(change).OfType<TextBox>().Single(b=>AutomationProperties.GetAutomationId(b)=="ExchangePath");
        move.Text=folder+" 2";
        True(change.Draft.Team==TeamMode.Auto,"Changing the destination of a publisher requires fresh opt-in");
        change.Close();
        var imported=new Wizard(pointer,(_,_,_)=>throw new Exception("Unexpected save"),recovered:p,startPage:2);
        Show(imported);
        True(imported.Draft.Team==TeamMode.Auto,"Unapproved imported profiles never publish without a deliberate choice");
        imported.Close();

        p.Team=TeamMode.Auto;
        var subscriber=new Loaded(p,AccountList.Empty,p.ConfigFile,null);
        owner.SetProfile(subscriber);
        var now=DateTimeOffset.UtcNow;
        var occupied=new Pulse(1,p.Installation,1,p.Employee,p.PC,now,Observation.Active,
            [new(catalog.Accounts[1].Key,now,false)]);
        var board=StatusEngine.Calculate(p,catalog,[new(occupied.Node,occupied,true,"")],now);
        var frame=new Frame(now,board,Inspection.Empty,"","",[]){Team=new TeamView(catalog,true)};
        owner.Render(frame); Pump();
        static bool Has(Window w,string id)=>Tree(w).OfType<Button>().Any(b=>b.IsVisible && AutomationProperties.GetAutomationId(b)==id);
        True(!Has(owner,"AddMail") && !Has(owner,"AddMailEmpty") && Has(owner,"Accounts"),
            "A reader can open the shared list but cannot publish from the main screen");
        Shot(owner,"team-reader",true);
        var modal=new DirectoryWindow(owner,catalog,[],true,profile:p,fromFolder:true);
        Show(modal);
        True(!Has(modal,"ImportEmails") && !Has(modal,"ExportTeam") && !Tree(modal).OfType<TextBox>().Any(x=>x.IsVisible),
            "The team directory offers no local mutation or hidden ID fields");
        Shot(modal,"team-directory",true);
        modal.Close();
        var idle=occupied with {State=Observation.Idle,Active=[]};
        var blank=StatusEngine.Calculate(p,AccountList.Empty,[new(idle.Node,idle,true,"")],now);
        owner.Render(frame with {Board=blank, Team=new TeamView(AccountList.Empty,true)}); Pump();
        True(!Has(owner,"AddMailEmpty") && Tree(owner).OfType<TextBlock>().Any(x=>x.Text=="Список команды пока пуст"),
            "An empty shared list stays read-only");
        owner.Render(frame with {Board=blank, Team=new TeamView(AccountList.Empty,false)}); Pump();
        True(Has(owner,"TeamSettings") && !Has(owner,"AddMailEmpty"),
            "The second PC waiting for the publisher is not asked to re-enter addresses");
        Shot(owner,"team-waiting");
        owner.Render(frame with {Board=blank, Team=null}); Pump();
        True(Has(owner,"AddMailEmpty"),"Local fallback restores entry on an unpublished share");
        var peer=occupied with {Installation=Guid.NewGuid(),PC="Визуализация 02",Employee="Данил"};
        var joined=StatusEngine.Calculate(p,catalog,[new(idle.Node,idle,true,""),new(peer.Node,peer,true,"")],now);
        owner.Render(frame with {Board=joined}); Pump();
        True(Tree(owner).OfType<TextBlock>().Any(x=>x.Text.StartsWith("На связи 2 из 2 ПК")) && Has(owner,"Computers"),
            "Discovered partner is visible from the main screen");
        Shot(owner,"team-connected",true);
        var computers=new ComputersWindow(owner,p,joined.Nodes);
        Show(computers);
        Shot(computers,"team-pcs",true);
        Press(computers,"AddComputer-"+peer.Installation.ToString("N"));
        True(computers.Result.Count==2 && p.Expected.Count==1,"Adding a discovered PC is staged until Save");
        computers.Close();
        owner.Width=1020; owner.Height=560;
    }
}

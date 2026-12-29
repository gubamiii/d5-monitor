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
        var profile = Profile.New();
        profile.Employee="Вера"; profile.PC="Студия 03";
        profile.Root=root;
        profile.Render=@"C:\Studio\D5 Render\d5_launcher.exe";
        profile.Logs=[@"C:\Studio\D5Config\source\logs"];
        var catalog=MailCatalog.Prepare(AccountList.Empty,"render01@example.invalid\nrender02@example.invalid").Result;
        var current=new Loaded(profile,catalog,profile.ConfigFile,null);
        var wizard=new Wizard(pointer,(_,_,_)=>throw new Exception("Unexpected save"),current);
        Show(wizard);
        Press(wizard,"ModeShared");
        wizard.Draft.Root=root;
        Press(wizard,"Next"); Press(wizard,"Next");
        True(wizard.Step==2 && wizard.Draft.Team==TeamMode.Auto,"Selecting a shared folder defaults to automatic discovery");
        var shared=Tree(wizard).OfType<TextBox>().Single(b=>AutomationProperties.GetAutomationId(b)=="ExchangePath");
        True(shared.IsVisible && shared.ActualWidth>160,"The team folder is editable without expanding advanced settings");
        shared.Text=folder;
        True(wizard.Draft.Dir(Place.Exchange)==folder,"The visible path configures the same status and team directory");
        Shot(wizard,"team-auto",true);
        Press(wizard,"TeamPublish");
        True(wizard.Draft.Team==TeamMode.Publish && Tree(wizard).OfType<TextBlock>().Any(x=>x.Text.Contains("к публикации — 2", StringComparison.OrdinalIgnoreCase)),
            "A new publisher previews the number of addresses from the local list");
        Shot(wizard,"team-publish",true);
        wizard.Width=650; Shot(wizard,"team-publish-narrow",true);
        Press(wizard,"TeamPersonal");
        True(wizard.Draft.Team==TeamMode.Personal,"Status-only exchange remains available");
        Press(wizard,"TeamAuto");
        wizard.Close();

        var p=profile.Copy(); p.Mode=Mode.Shared; p.Overrides[Place.Exchange]=folder;
        p.Team=TeamMode.Publish;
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
        owner.Render(frame with {Board=blank, Team=null}); Pump();
        True(Has(owner,"AddMailEmpty"),"Local fallback restores entry on an unpublished share");
        owner.Width=1020; owner.Height=560;
    }
}

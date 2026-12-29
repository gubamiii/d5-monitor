namespace D5Monitor.Core;

// Resolve the entire snapshot before changing anything. Pairing is one-to-one,
// including simultaneous editors and any IDs already entered by hand.
internal sealed record MailBindings(AccountList Catalog, HashSet<string>? Conflicts)
{
    internal static MailBindings Resolve(AccountList catalog, Inspection inspection)
    {
        if (inspection.Detected.Count == 0 || !catalog.Accounts.Exists(a => MailCatalog.IsMailKey(a.Key)))
            return new(catalog, null);

        // Most observations have just one editor. Avoid rebuilding two full catalog
        // indexes for each poll of the same session.
        Dictionary<string, string> incoming = new(StringComparer.Ordinal);
        Dictionary<string, string> reverse = new(StringComparer.Ordinal);
        HashSet<string> conflicts = new(StringComparer.Ordinal);
        foreach (var d in inspection.Detected)
        {
            if (d.MailConflict) conflicts.Add(d.Id);
            if (d.MailKey is not string key) continue;
            if (incoming.TryGetValue(key, out string? other) && other != d.Id)
            { conflicts.Add(other); conflicts.Add(d.Id); }
            if (reverse.TryGetValue(d.Id, out string? before) && before != key) conflicts.Add(d.Id);
            incoming[key] = d.Id;
            reverse[d.Id] = key;

            var manual = catalog.Accounts.Find(a => a.D5Id == d.Id);
            var match = catalog.Accounts.Find(a => a.Key == key);
            if (match != null && match.D5Id != "" && match.D5Id != d.Id ||
                manual != null && manual.Key != key && (match != null || MailCatalog.IsMailKey(manual.Key)))
                conflicts.Add(d.Id);
        }

        // Even when a different editor is uncertain, existing unambiguous ID
        // matches still stand. Never learn new associations from a partial read.
        if (inspection.Failed || inspection.Uncertain || inspection.SignedOut || conflicts.Count > 0)
            return new(catalog, conflicts.Count == 0 ? null : conflicts);
        List<Account>? changed = null;
        foreach (var (key, id) in incoming)
        {
            if (!Names.Id(id) || !MailCatalog.IsMailKey(key)) continue;
            var account = catalog.Accounts.Find(a => a.Key == key);
            if (account == null || account.D5Id != "") continue;
            changed ??= [.. catalog.Accounts];
            changed[changed.IndexOf(account)] = account with { D5Id = id };
        }
        return new(changed == null ? catalog : new AccountList(catalog.Format, changed).Check(), null);
    }

    internal Inspection Filter(Inspection report) => Conflicts == null ? report : report with
    {
        Uncertain = true, SignedOut = false,
        Detected = report.Detected.Where(d => !Conflicts.Contains(d.Id)).ToList()
    };
}

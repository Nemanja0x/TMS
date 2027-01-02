using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;
using Tms.Domain;

namespace Tms.Application;

/// <summary>Vrste izmena za koje administrator može da traži odobrenje drugog lica.</summary>
public static class ApprovalKinds
{
    public const string Access = "access", Terminal = "terminal", Limits = "limits", Tanks = "tanks", Blending = "blending", Security = "security";
    public static readonly IReadOnlyList<(string Key, string Title, string Permission)> All = new[]
    {
        (Access, "Korisnici, uloge i prava, povezivanje naloga firme i poništavanje druge potvrde", Permissions.UsersManage), (Terminal, "Podešavanja terminala", Permissions.MasterEdit),
        (Limits, "Granice dozvoljene razlike u bilansu", Permissions.StockManage),
        (Tanks, "Granice i podešavanja nadzora rezervoara", TankWatchFeature.Manage), (Blending, "Pravila mešanja, spojivosti i osobina robe", BlendingFeature.Approve), (Security, "Bezbednosna podešavanja", SitesFeature.SecurityManage)
    };
}
public record IdInput(int Id);
public record UserChange(int Id, UserInput Input);
/// <param name="Owner">Korisnik na koga se izmena odnosi; on je ne može sam odobriti.</param>
public record ApprovalDraft(string Title, int? TargetId, List<AuditChange> Changes, int? Owner = null);
/// <summary>Izmena koja može da čeka: kako se opisuje i kako se izvršava. Nova se priključuje jednom stavkom u <see cref="ApprovalActions"/>.</summary>
public sealed record ApprovalAction(string Key, string Kind, Type Input, Func<object, ApprovalDraft> Describe, Action<object> Apply);

/// <summary>Spisak izmena koje mogu da čekaju odobrenje. Izvršavaju se kroz iste službe i provere kao neposredna izmena.</summary>
public class ApprovalActions
{
    public IReadOnlyList<ApprovalAction> All { get; }
    private readonly ITmsStore _store;
    public ApprovalActions(ITmsStore store, UserService users, TerminalService terminal, BalanceService balance, SecuritySettingsService security, SecondFactorService factors, CompanySignInService company,
        TankWatchBook tanks, BlendKit blending, BlendQualityService quality, GoodsCompatibilityService fit, GoodsConditionService goods)
    {
        _store = store;
        All = new[]
        {
            On<Role>("role", ApprovalKinds.Access, r => Entity("Uloga {0}", r.Name, r), r => users.SaveRole(r)),
            On<IdInput>("role.delete", ApprovalKinds.Access, r => new($"Brisanje uloge {store.Get<Role>(r.Id).Name}", r.Id, new()), r => users.DeleteRole(r.Id)),
            On<UserChange>("user", ApprovalKinds.Access, c => User(c, users), c => users.Save(c.Id, c.Input)),
            On<IdInput>("factor.reset", ApprovalKinds.Access, r => new($"Poništavanje druge potvrde korisniku {store.Get<User>(r.Id).Username}", r.Id, new(), r.Id), r => factors.Reset(r.Id)),
            On<LinkInput>("identity", ApprovalKinds.Access, r => Link(r), r => company.Link(r)),
            On<TerminalSettings>("terminal", ApprovalKinds.Terminal, t => Settings("Podešavanja terminala", terminal.Current(), t), t => terminal.Save(t)),
            On<BalanceRule>("balance.rule", ApprovalKinds.Limits, r => r.Id == 0 ? new("Novo pravilo za dozvoljenu razliku", null, New(r)) : new("Pravilo za dozvoljenu razliku", r.Id, Audit.Diff(store.Get<BalanceRule>(r.Id), r)), r => balance.Save(r)),
            On<IdInput>("balance.rule.delete", ApprovalKinds.Limits, r => new("Brisanje pravila za dozvoljenu razliku", r.Id, New(store.Get<BalanceRule>(r.Id)).Select(c => new AuditChange { Field = c.Field, Old = c.New }).ToList()), r => balance.DeleteRule(r.Id)),
            On<TankLimits>("tank.limits", ApprovalKinds.Tanks, x => { var tank = tanks.Check(x); return Replace($"Granice za alarme, rezervoar {tank.Name}", tanks.Limits().FirstOrDefault(l => l.TankId == tank.Id), x); }, x => tanks.SaveLimits(x.TankId, x)),
            On<TankWatchSettings>("tank.settings", ApprovalKinds.Tanks, x => { tanks.Check(x); return Settings("Podešavanja nadzora rezervoara", tanks.Settings(), x); }, x => tanks.SaveSettings(x)),
            On<BlendSettings>("blend.settings", ApprovalKinds.Blending, x => { blending.Check(x); return Settings("Podešavanja mešanja", blending.Settings(), x); }, x => blending.Save(x)),
            On<BlendPropertyRule>("blend.rule", ApprovalKinds.Blending, x => Rule($"Pravilo za računanje svojstva {quality.Check(x)}", x), x => quality.Save(x)),
            On<IdInput>("blend.rule.delete", ApprovalKinds.Blending, r => Gone($"Brisanje pravila za računanje svojstva {store.Get<BlendPropertyRule>(r.Id).Property}", store.Get<BlendPropertyRule>(r.Id)), r => blending.Delete<BlendPropertyRule>(r.Id)),
            On<BlendFormula>("blend.formula", ApprovalKinds.Blending, x => Rule($"Dozvoljeni sastojci za robu {quality.Check(x)}", x), x => quality.Save(x)),
            On<IdInput>("blend.formula.delete", ApprovalKinds.Blending, r => Gone($"Brisanje dozvoljenih sastojaka za robu {Goods(store.Get<BlendFormula>(r.Id).MaterialId)}", store.Get<BlendFormula>(r.Id)), r => blending.Delete<BlendFormula>(r.Id)),
            On<CompatibilityRule>("blend.fit", ApprovalKinds.Blending, x => Rule($"Spojivost robe {fit.Check(x)}", x), x => fit.Save(x)),
            On<IdInput>("blend.fit.delete", ApprovalKinds.Blending, r => { var x = store.Get<CompatibilityRule>(r.Id); return Gone($"Brisanje spojivosti robe {Goods(x.PreviousMaterialId)} -> {Goods(x.NextMaterialId)}", x); }, r => blending.Delete<CompatibilityRule>(r.Id)),
            On<GoodsProfile>("blend.goods", ApprovalKinds.Blending, x => Rule($"Osobine i granice robe {goods.Check(x)}", x), x => goods.Save(x)),
            On<IdInput>("blend.goods.delete", ApprovalKinds.Blending, r => Gone($"Brisanje osobina i granica robe {Goods(store.Get<GoodsProfile>(r.Id).MaterialId)}", store.Get<GoodsProfile>(r.Id)), r => blending.Delete<GoodsProfile>(r.Id)),
            On<SecuritySettings>("security", ApprovalKinds.Security, s => Settings("Bezbednosna podešavanja", security.Current(), s), s => security.Save(s))
        };
    }
    private static ApprovalAction On<T>(string key, string kind, Func<T, ApprovalDraft> describe, Action<T> apply) => new(key, kind, typeof(T), x => describe((T)x), x => apply((T)x));
    private static List<AuditChange> New(Entity e) => Audit.Describe(e).Select(d => new AuditChange { Field = d.Field, New = d.Value }).ToList();
    private ApprovalDraft Entity<T>(string title, string name, T e) where T : Entity => new(title.Replace("{0}", name), e.Id == 0 ? null : e.Id, e.Id == 0 ? New(e) : Audit.Diff(_store.Get<T>(e.Id), e));
    private static ApprovalDraft Settings<T>(string title, T old, T next) where T : Entity => new(title, old.Id, Audit.Diff(old, next));
    private string Goods(int id) => _store.Find<Material>(id)?.Name ?? $"#{id}";
    private ApprovalDraft Replace<T>(string title, T? old, T next) where T : Entity => new(title, old?.Id, Named(old is null ? New(next) : Audit.Diff(old, next)));
    private ApprovalDraft Rule<T>(string title, T x) where T : Entity
    {
        if (x.Id == 0) return Replace(title, null, x);
        var old = _store.Get<T>(x.Id); Concurrency.Check(old, x.Version); return Replace(title, old, x);
    }
    private ApprovalDraft Gone(string title, Entity e) => new(title, e.Id, Named(New(e).Select(c => new AuditChange { Field = c.Field, Old = c.New }).ToList()));
    /// <summary>Ko odobrava vidi naziv robe i rezervoara, a ne njihov broj u bazi.</summary>
    private List<AuditChange> Named(List<AuditChange> changes)
    {
        string? Show(string field, string? value) => value is null ? null : field.EndsWith("aterialId", StringComparison.Ordinal) && int.TryParse(value, out var id) ? Goods(id)
            : field == "tankId" && int.TryParse(value, out var tank) ? _store.Find<Tank>(tank)?.Name ?? value : Regex.Replace(value, @"\bmaterialId=(\d+)", m => "materialId=" + Goods(int.Parse(m.Groups[1].Value)));
        return changes.Select(c => new AuditChange { Field = c.Field, Old = Show(c.Field, c.Old), New = Show(c.Field, c.New) }).ToList();
    }
    private ApprovalDraft Link(LinkInput r)
    {
        var x = _store.Get<CompanyIdentity>(r.IdentityId); string? Name(int? id) => _store.Find<User>(id)?.Username;
        return new($"Povezivanje naloga firme {x.Email ?? x.Subject}", x.Id, new() { new() { Field = "user", Old = Name(x.UserId), New = Name(r.UserId) } }, r.UserId);
    }
    private ApprovalDraft User(UserChange c, UserService users)
    {
        var i = c.Input; var old = c.Id == 0 ? null : _store.Get<User>(c.Id); var changes = new List<AuditChange>(); string? Role(int? id) => _store.Find<Role>(id)?.Name; string? Firm(int? id) => _store.Find<Company>(id)?.Name; const string hidden = "(skriveno)";
        void Field(string name, string? before, string? after) { before = string.IsNullOrEmpty(before) ? null : before; after = string.IsNullOrEmpty(after) ? null : after; if (before != after) changes.Add(new() { Field = name, Old = before, New = after }); }
        Guard.Required(i.Username, "Korisničko ime"); if (!string.IsNullOrEmpty(i.Password) || old is null) users.Policy.Check(i.Password, i.Username, i.FirstName, i.LastName);
        Field("username", old?.Username, i.Username.Trim()); Field("firstName", old?.FirstName, i.FirstName); Field("lastName", old?.LastName, i.LastName); Field("role", Role(old?.RoleId), Role(i.RoleId)); Field("company", Firm(old?.CompanyId), Firm(i.CompanyId));
        Field("active", old is null ? null : old.Active ? "da" : "ne", old is null || i.Active ? "da" : "ne"); Field("cardSerial", old?.CardSerial, i.CardSerial?.Trim());
        if (!string.IsNullOrEmpty(i.Password)) changes.Add(new() { Field = "password", Old = old is null ? null : hidden, New = hidden }); if (!string.IsNullOrWhiteSpace(i.Pin)) changes.Add(new() { Field = "pin", New = hidden });
        return new(old is null ? $"Novi korisnik {i.Username.Trim()}" : $"Korisnik {old.Username}", old?.Id, changes, old?.Id);
    }
}

public record ApprovalView(int Id, string Title, string Kind, List<AuditChange> Changes, string? ProposedBy, DateTime CreatedUtc, DateTime ExpiresUtc, ApprovalStatus Status, string? DecidedBy, DateTime? DecidedUtc, string? Reason, bool Mine, bool CanDecide);

/// <summary>Odobrenje drugog lica: izmena se zapiše i čeka, a izvršava se tek kada je odobri neko drugi sa istim pravom.</summary>
public class ApprovalService
{
    public const string PendingCode = "APPROVAL_PENDING";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    private readonly ITmsStore _store; private readonly Journal _journal; private readonly IOperatorContext _operator; private readonly SecuritySettingsService _settings; private readonly ApprovalActions _actions; private readonly EmergencyOptions _emergency; private readonly IDataProtector _protector;
    public ApprovalService(ITmsStore store, Journal journal, IOperatorContext op, SecuritySettingsService settings, ApprovalActions actions, IOptions<EmergencyOptions> emergency, IDataProtectionProvider protection)
    { _store = store; _journal = journal; _operator = op; _settings = settings; _actions = actions; _emergency = emergency.Value; _protector = protection.CreateProtector("Tms.Approval"); }

    private ApprovalAction Action(string key) => _actions.All.First(a => a.Key == key);
    private static string Permission(string kind) => ApprovalKinds.All.First(k => k.Key == kind).Permission;
    /// <summary>Bezbednosna podešavanja čekaju čim je bilo koja vrsta uključena; inače bi prvi korak zaobilaženja bio da se odobravanje isključi.</summary>
    public bool On(string kind) => !_emergency.ApprovalsOff && _settings.Current().Approvals is var on && (on.Contains(kind) || kind == ApprovalKinds.Security && on.Count > 0);

    /// <summary>Izvršava izmenu odmah, ili je, ako ta vrsta traži odobrenje, zapisuje i prekida greškom 409 sa oznakom <see cref="PendingCode"/>.</summary>
    public TResult Run<TInput, TResult>(string action, TInput input, Func<TResult> now) where TInput : notnull
    {
        var a = Action(action); if (!On(a.Kind)) return now();
        if (_operator.UserId is not { } me) throw new TmsException("Ova izmena čeka odobrenje drugog lica, pa može da je predloži samo prijavljen korisnik.", 403);
        var draft = a.Describe(input); var t = _journal.Now;
        if (draft.TargetId is not null && draft.Changes.Count == 0 && !action.EndsWith(".delete", StringComparison.Ordinal) && action != "factor.reset") return now();       // ništa se ne menja
        if (_store.Set<ApprovalRequest>().Any(r => r.Status == ApprovalStatus.Waiting && r.Action == action && r.TargetId == draft.TargetId && r.Title == draft.Title && r.ExpiresUtc > t)) throw TmsException.Conflict("Za ovaj zapis već čeka jedna izmena. Prvo odlučite o njoj.");
        var request = _store.Add(new ApprovalRequest { Action = action, Kind = a.Kind, TargetId = draft.TargetId, Title = draft.Title, Changes = draft.Changes, Permission = Permission(a.Kind), ProposedById = me, ProposedBy = _journal.Operator, CreatedUtc = t, ExpiresUtc = t.AddHours(_settings.Current().ApprovalHours), Payload = _protector.Protect(JsonSerializer.Serialize(input, Json)) });
        _journal.Write(LogCategory.Operator, $"Predložena izmena čeka odobrenje: {request.Title}.");
        throw new TmsException("Izmena je zapisana i čeka odobrenje drugog lica.", 409, new[] { PendingCode }) { KeepChanges = true };
    }
    public void Run<TInput>(string action, TInput input, Action now) where TInput : notnull => Run(action, input, () => { now(); return 0; });

    private int? Owner(ApprovalRequest r) => r.Payload is null ? null : Action(r.Action).Describe(Read(r)).Owner;
    private object Read(ApprovalRequest r)
    {
        try { return JsonSerializer.Deserialize(_protector.Unprotect(r.Payload!), Action(r.Action).Input, Json)!; }
        catch (CryptographicException) { throw TmsException.Conflict("Predlog ne može da se pročita, jer servis više nema ključ kojim je zaštićen. Odbijte ga i predložite izmenu ponovo."); }
    }

    public ApprovalView View(ApprovalRequest r)
    {
        var mine = _operator.UserId is { } me && r.ProposedById == me; var waiting = r.Status == ApprovalStatus.Waiting && r.ExpiresUtc > _journal.Now;
        return new(r.Id, r.Title, r.Kind, r.Changes, r.ProposedBy, r.CreatedUtc, r.ExpiresUtc, r.Status == ApprovalStatus.Waiting && !waiting ? ApprovalStatus.Expired : r.Status, r.DecidedBy, r.DecidedUtc, r.Reason, mine, waiting && !mine && _operator.UserId is not null && _operator.Has(r.Permission));
    }
    /// <summary>Svoje predloge vidi svako, a tuđe samo ko ima pravo da o njima odluči.</summary>
    public List<ApprovalView> List() => _store.Set<ApprovalRequest>().OrderByDescending(r => r.Id).Take(200).ToList().Where(r => r.ProposedById == _operator.UserId || _operator.Has(r.Permission)).Select(View).ToList();

    public ApprovalView Decide(int id, bool approve, string? reason)
    {
        var r = _store.Get<ApprovalRequest>(id); if (_operator.UserId is not { } me) throw new TmsException("O predlogu odlučuje samo prijavljen korisnik.", 403);
        if (!_operator.Has(r.Permission) && r.ProposedById != me) throw new TmsException("Predlog može da odobri samo neko sa istim pravom koje izmena traži.", 403);
        if (r.Status != ApprovalStatus.Waiting) throw TmsException.Conflict("O ovom predlogu je već odlučeno.");
        if (r.ExpiresUtc <= _journal.Now) { Close(r, ApprovalStatus.Expired, null, null); throw new TmsException("Predlog je istekao. Predložite izmenu ponovo.", 409) { KeepChanges = true }; }
        if (r.ProposedById == me) throw new TmsException("Svoj predlog ne možete sami da odobrite; možete samo da ga povučete.", 403);
        if (!approve) { Guard.Required(reason, "Razlog"); Close(r, ApprovalStatus.Refused, me, reason!.Trim()); _journal.Write(LogCategory.Operator, $"Odbijena izmena: {r.Title}. Razlog: {r.Reason}"); return View(r); }
        // Predlog ne važi više od onoga ko ga je dao: ko je u međuvremenu izgubio pravo ili nalog, ne može da ga sprovede preko drugog.
        if (_store.Find<User>(r.ProposedById) is not { Active: true, CompanyId: null } author || _store.Find<Role>(author.RoleId)?.Permissions.Contains(r.Permission) != true) throw TmsException.Conflict("Onaj ko je predložio izmenu više nema pravo na nju. Odbijte predlog.");
        var input = Read(r); if (Action(r.Action).Describe(input).Owner == me) throw new TmsException("Izmenu svog naloga ne možete sami da odobrite.", 403);
        Action(r.Action).Apply(input); Close(r, ApprovalStatus.Approved, me, string.IsNullOrWhiteSpace(reason) ? null : reason.Trim());
        _journal.Write(LogCategory.Operator, $"Odobrena izmena: {r.Title}. Predložio: {r.ProposedBy}."); return View(r);
    }
    public ApprovalView Withdraw(int id)
    {
        var r = _store.Get<ApprovalRequest>(id); if (_operator.UserId is null || r.ProposedById != _operator.UserId) throw new TmsException("Povući možete samo svoj predlog.", 403);
        if (r.Status != ApprovalStatus.Waiting) throw TmsException.Conflict("O ovom predlogu je već odlučeno."); Close(r, ApprovalStatus.Withdrawn, _operator.UserId, null); _journal.Write(LogCategory.Operator, $"Povučena izmena: {r.Title}."); return View(r);
    }
    private void Close(ApprovalRequest r, ApprovalStatus status, int? by, string? reason) => Close(r, status, by, by is null ? null : _journal.Operator, reason, _journal.Now);
    private static void Close(ApprovalRequest r, ApprovalStatus status, int? by, string? name, string? reason, DateTime now) { r.Status = status; r.DecidedById = by; r.DecidedBy = name; r.Reason = reason; r.DecidedUtc = now; r.Payload = null; }
    /// <summary>Istekli predlozi se zatvaraju i njihov sadržaj se briše.</summary>
    public static void Expire(ITmsStore store, DateTime now) { foreach (var r in store.Set<ApprovalRequest>().Where(r => r.Status == ApprovalStatus.Waiting && r.ExpiresUtc <= now).ToList()) Close(r, ApprovalStatus.Expired, null, null, null, now); }
}

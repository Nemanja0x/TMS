using Microsoft.EntityFrameworkCore;
using Tms.Domain;

namespace Tms.Infrastructure.Persistence.Postgres;

/// <summary>Tabele za funkciju: elektronske otpremnice i akcizne poruke.</summary>
internal static class DeliveryNotesTables
{
    public static void Map(ModelBuilder model)
    {
        model.Map<DeliveryNote>("delivery_notes", e =>
        {
            e.OwnsOne(x => x.Sender, o => o.ToJson()); e.OwnsOne(x => x.Receiver, o => o.ToJson()); e.OwnsOne(x => x.Carrier, o => o.ToJson()); e.OwnsOne(x => x.From, o => o.ToJson()); e.OwnsOne(x => x.To, o => o.ToJson()); e.OwnsMany(x => x.Lines, o => { o.ToJson(); o.OwnsOne(l => l.Hazard); }); e.OwnsMany(x => x.History, o => o.ToJson());
            e.HasIndex(x => x.ShipmentId); e.HasIndex(x => x.Status); e.HasIndex(x => x.Number); e.HasIndex(x => x.OfficialId);
        });
        model.Map<DeliveryMessage>("delivery_messages", e => { e.HasIndex(x => x.NoteId); e.HasIndex(x => x.Status); e.HasIndex(x => x.RequestId).IsUnique(); });
        model.Map<DeliveryParty>("delivery_parties", e => { e.OwnsOne(x => x.Data, o => o.ToJson()); e.HasIndex(x => x.CompanyId); });
        model.Map<DeliveryHazard>("delivery_hazards", e => { e.OwnsOne(x => x.Data, o => o.ToJson()); e.HasIndex(x => x.ProductId); });
        model.Map<DeliveryNoteSettings>("delivery_note_settings"); model.Map<DeliverySync>("delivery_sync");
        model.Map<EmcsDraft>("emcs_drafts", e => { e.OwnsOne(x => x.Consignor, o => o.ToJson()); e.OwnsOne(x => x.Consignee, o => o.ToJson()); e.HasIndex(x => x.ExciseDocumentId); });
    }
}

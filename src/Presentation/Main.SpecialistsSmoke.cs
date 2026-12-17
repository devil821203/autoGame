using Cultivation.Domain;
using Cultivation.Simulation;
using Godot;

namespace Cultivation.Presentation;

public partial class Main
{
    private async void SpecialistsSmokeTest()
    {
        try
        {
            CreateMortalCultivationWorld(); var w = engine.Snapshot();
            foreach (var role in Enum.GetValues<TestProfession>().Where(role => role is not (TestProfession.None or TestProfession.Cook)))
                if (w.Characters.Count(a => a.TestProfession == role) != 1) throw new Exception("Missing specialist " + role);
            var doctor = w.Characters.Single(a => a.TestProfession == TestProfession.Physician);
            w.PlayerAutoSchedule = false;
            w.Characters = w.Characters.Select(a => a.Id == w.ControlledCharacterId ? a with { Health = 50, RegionId = doctor.RegionId, DemoLocationId = doctor.DemoLocationId, HexPosition = doctor.HexPosition } : a).ToList();
            engine = new(w); Render();
            paidServices.Select(doctor.Id, "medical", ServiceMaterialSource.Provider);
            if (!paidServices.CanRequest || !paidServices.DisplayText.Contains("總價 9")) throw new Exception("Provider quote missing");
            VerifyPaidServiceSelection(doctor, engine.Snapshot());
            paidServices.Request(); if (!engine.Step().Single().Accepted) throw new Exception("UI commission rejected"); Render();
            string digest = WorldCodec.Digest(engine.Snapshot()); Save(); Load(); Render();
            if (WorldCodec.Digest(engine.Snapshot()) != digest) throw new Exception("Commission save changed state");
            engine.Step(); Render();
            if (!engine.Snapshot().PaidServiceReceipts.Single().Success) throw new Exception("Commission did not settle");
            characterJournal.SelectActor(doctor.Id); ObserveCharacter();
            if (characterJournal.SelectedActorId != doctor.Id) throw new Exception("Provider journal selection unavailable");
            characterAttributes.Refresh(engine.Snapshot(), engine); characterAttributes.SelectActor(doctor.Id);
            if (!characterAttributes.DisplayText.Contains("醫師01")) throw new Exception("Specialist attributes missing");
            characterAttributes.Hide(); characterJournal.Hide();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            GD.Print("SPECIALISTS_PAID_SERVICE_UI_SMOKE_PASS"); GetTree().Quit();
        }
        catch (Exception e) { GD.PrintErr("SPECIALISTS_PAID_SERVICE_UI_SMOKE_FAIL: " + e); GetTree().Quit(1); }
    }

    private void VerifyPaidServiceSelection(CharacterState doctor, WorldState original)
    {
        int requests = 0;
        void CountRequest(ActionIntent _) => requests++;
        paidServices.Requested += CountRequest;
        try
        {
            var recovered = engine.Snapshot();
            recovered.Characters = recovered.Characters.Select(person =>
                person.Id == recovered.ControlledCharacterId ? person with { Health = 100 } : person).ToList();
            engine = new(recovered);
            paidServices.Request();
            if (paidServices.CanRequest || requests != 0)
                throw new Exception("Stale treatment remained available after recovery");

            engine = new(original);
            paidServices.Refresh(original);
            if (!paidServices.CanRequest)
                throw new Exception("Available treatment selection was lost");

            var providerUnavailable = engine.Snapshot();
            var pharmacist = providerUnavailable.Characters.Single(person => person.TestProfession == TestProfession.Pharmacist);
            providerUnavailable.Characters = providerUnavailable.Characters.Select(person =>
                person.Id == doctor.Id ? person with { Hostile = true } :
                person.Id == pharmacist.Id ? person with { RegionId = doctor.RegionId, DemoLocationId = doctor.DemoLocationId, HexPosition = doctor.HexPosition } :
                person).ToList();
            engine = new(providerUnavailable);
            paidServices.Request();
            if (paidServices.CanRequest || requests != 0 || paidServices.DisplayText.Contains("總價"))
                throw new Exception("Unavailable doctor was replaced without a new selection");

            engine = new(original);
            paidServices.Refresh(original);
            paidServices.Select(doctor.Id, "missing-service", ServiceMaterialSource.Provider);
            paidServices.Request();
            if (paidServices.CanRequest || requests != 0)
                throw new Exception("Missing service was replaced without a new selection");

            paidServices.Select(doctor.Id, "medical", ServiceMaterialSource.Provider);
            if (!paidServices.CanRequest)
                throw new Exception("Treatment did not recover after explicitly selecting the doctor and service");
            GD.Print("PAID_SERVICE_SELECTION_PASS");
        }
        finally
        {
            paidServices.Requested -= CountRequest;
        }
    }
}

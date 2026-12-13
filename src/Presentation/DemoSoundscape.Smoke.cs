using Cultivation.Domain;
using Cultivation.Simulation;
using Godot;

namespace Cultivation.Presentation;

public partial class DemoSoundscape
{
    internal async void Verify(DisplaySettingsButton settings)
    {
        try
        {
            var capture=new AudioEffectCapture();
            int slot=AudioServer.GetBusEffectCount(0);
            AudioServer.AddBusEffect(0,capture);
            await ToSignal(GetTree().CreateTimer(.35),SceneTreeTimer.SignalName.Timeout);
            int frames=capture.GetFramesAvailable();
            float peak=frames==0 ? 0 : capture.GetBuffer(frames).Max(frame=>Math.Max(Math.Abs(frame.X),Math.Abs(frame.Y)));
            AudioServer.RemoveBusEffect(0,slot);
            if(peak<=0 || !music.Playing) throw new InvalidOperationException("Opening music produced no mixed samples");
            var role=GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(r=>r.Id=="wanderer");
            var world=PlayableDemoScenario.Create("聲音驗收",73419,role);
            int index=world.Characters.FindIndex(c=>c.Id==world.ControlledCharacterId);
            var actor=world.Characters[index];
            Observe(world,world);
            Operate();
            if(effects.Stream!=click || !effects.Playing) throw new InvalidOperationException("No operation cue");
            world.Characters[index]=actor with {DemoLocationId="grove"};
            Observe(world,world);
            if(!environment.Playing) throw new InvalidOperationException("No grove ambience");
            world.LifeSystem!.Receipts.Add(new("fixture:craft",actor.Id,0,"ointment","ointment"));
            Observe(world,world);
            if(effects.Stream!=work) throw new InvalidOperationException("No work cue");
            world.BoardBattle=new(){Fighters=[new(actor.Id,default,new(0,0),1,1)]};
            world.Events.Add(new(world.NextSequence++,0,world.BoardBattle.Id,"BoardAttacked","fixture"));
            Observe(world,world);
            if(effects.Stream!=battle) throw new InvalidOperationException("No local battle cue");
            var combatCues = new (string Kind, AudioStreamWav Stream)[]
            {
                ("BoardTechniqueUsed", technique), ("BoardElementImbued", technique),
                ("BoardChannelAttack", technique), ("BoardEarthStepUsed", earthStep), ("BoardReinforced", protection)
            };
            foreach (var (kind, stream) in combatCues)
            {
                world.Events.Add(new(world.NextSequence++, 0, world.BoardBattle.Id, kind, "fixture"));
                world.Events.Add(new(world.NextSequence++, 0, world.BoardBattle.Id, "BoardAttacked", "fixture"));
                Observe(world, world);
                if (effects.Stream != stream || !effects.Playing)
                    throw new InvalidOperationException($"Battle action was masked by its hit: {kind}");
            }
            world.Events.Add(new(world.NextSequence++, 0, "fixture:medicine", "MedicineUsed", $"{actor.Id}:bleeding-powder"));
            Observe(world, world);
            if (effects.Stream != medicine || !effects.Playing)
                throw new InvalidOperationException("No local medicine cue");
            effects.Stop();
            world.Events.Add(new(world.NextSequence++, 0, "fixture:another:battle", "BoardEarthStepUsed", "fixture"));
            world.Events.Add(new(world.NextSequence++, 0, world.BoardBattle.Id, "BoardEarthStepRejected", "fixture"));
            world.Events.Add(new(world.NextSequence++, 0, "fixture:another:medicine", "MedicineUsed", "another:resident:bleeding-powder"));
            Observe(world, world);
            if (effects.Playing) throw new InvalidOperationException("Rejected or unrelated action played a battle cue");
            long id=world.NextSequence++;
            world.Events.Add(new(id,0,"fixture:private","Offer","fixture"));
            world.Notifications.Add(new(id,"another-resident"));
            Observe(world,world);
            if(effects.Playing) throw new InvalidOperationException("Private notification replayed");
            id=world.NextSequence++;
            world.Events.Add(new(id,0,"fixture:public","Offer","fixture"));
            world.Notifications.Add(new(id,actor.Id));
            string before=WorldCodec.Digest(world);
            Observe(world,world);
            if(effects.Stream!=notice || !effects.Playing) throw new InvalidOperationException("No delivered notice cue");
            effects.Stop();
            Observe(world,world);
            Observe(world,new object());
            if(effects.Playing || before!=WorldCodec.Digest(world)) throw new InvalidOperationException("Refresh or load repeated an event or changed the world");
            var popup=settings.GetPopup();
            popup.EmitSignal(PopupMenu.SignalName.IdPressed,1L);
            if(!Muted || music.Playing || environment.Playing) throw new InvalidOperationException("Mute did not stop playback");
            popup.EmitSignal(PopupMenu.SignalName.IdPressed,1L);
            if(Muted || !music.Playing || !environment.Playing) throw new InvalidOperationException("Sound did not resume");
            GD.Print(FormattableString.Invariant($"DEMO_SOUND_PASS music_frames={frames} peak={peak:F5} operation ambience work battle technique element channel earth-step protection medicine local-only delivered-event mute load"));
            GetTree().Quit();
        }
        catch(Exception error){GD.PushError(error.ToString());GetTree().Quit(1);}
    }
}

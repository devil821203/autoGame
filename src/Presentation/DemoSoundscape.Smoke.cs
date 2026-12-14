using System.Buffers.Binary;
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
            int waveformPeak = VerifyWaveforms();
            var capture=new AudioEffectCapture();
            int slot=AudioServer.GetBusEffectCount(0);
            AudioServer.AddBusEffect(0,capture);
            await ToSignal(GetTree().CreateTimer(.35),SceneTreeTimer.SignalName.Timeout);
            int frames=capture.GetFramesAvailable();
            float peak=frames==0 ? 0 : capture.GetBuffer(frames).Max(frame=>Math.Max(Math.Abs(frame.X),Math.Abs(frame.Y)));
            AudioServer.RemoveBusEffect(0,slot);
            if(!float.IsFinite(peak) || peak<=0 || !music.Playing) throw new InvalidOperationException("Opening music produced no valid mixed samples");
            if (peak >= 1) throw new InvalidOperationException("Opening music clipped in the master mix");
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
            var shore = PlayableDemoScenario.Create("岸邊採集聲音", 73419, role);
            var map = shore.HexMap!;
            var lakes = map.Tiles.Where(tile => tile.Terrain == HexTerrain.Lake).Select(tile => tile.Coord).ToHashSet();
            var bank = map.Tiles.First(tile => !tile.Forest && HexNavigation.Passable(tile) &&
                tile.Settlement is null && tile.PlaceId is null && !map.Sites.Any(site => site.Anchor == tile.Coord) &&
                tile.Coord.Neighbors().Any(lakes.Contains) && RegionGeometry.At(map, tile.Coord) is not null).Coord;
            int gathererIndex = shore.Characters.FindIndex(person => person.Id == shore.ControlledCharacterId);
            var gatherer = shore.Characters[gathererIndex];
            shore.Characters[gathererIndex] = gatherer with
            {
                HexPosition = bank, RegionId = RegionGeometry.At(map, bank)!.Id, DemoLocationId = bank.ToString()
            };
            var forage = new SimulationEngine(shore);
            Observe(forage.Snapshot(), forage);
            effects.Stop();
            forage.Submit(new("shore-sound-probe", gatherer.Id, bank.ToString(), "food", 1, 0,
                DecisionSource.Player, ActionKind.GatherWildFood));
            forage.AdvanceTo(DiscreteTime.SecondsPerStep(shore));
            var result = forage.Snapshot();
            Observe(result, forage);
            if (effects.Stream != work || !effects.Playing || result.HexMap!.DemoForage!.Harvests.Count != 1)
                throw new InvalidOperationException("A successful shoreline harvest did not play the local work cue");
            effects.Stop();
            Observe(result, forage);
            if (effects.Playing) throw new InvalidOperationException("A shoreline receipt replayed the work cue");
            Observe(world, world);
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
            GD.Print(FormattableString.Invariant($"DEMO_SOUND_PASS music_frames={frames} peak={peak:F5} waveform_peak={waveformPeak} operation ambience work shore-work battle technique element channel earth-step protection medicine local-only delivered-event mute load"));
            GetTree().Quit();
        }
        catch(Exception error){GD.PushError(error.ToString());GetTree().Quit(1);}
    }

    private int VerifyWaveforms()
    {
        var waveforms = new (string Name, AudioStreamWav Stream)[]
        {
            ("music", (AudioStreamWav)music.Stream), ("environment", (AudioStreamWav)environment.Stream),
            ("operation", click), ("work", work), ("battle", battle), ("notice", notice),
            ("technique", technique), ("earth step", earthStep), ("protection", protection), ("medicine", medicine)
        };
        int maximum = 0;
        foreach (var (name, stream) in waveforms)
        {
            byte[] samples = stream.Data;
            if (stream.Format != AudioStreamWav.FormatEnum.Format16Bits || stream.MixRate != Rate ||
                stream.Stereo || samples.Length == 0 || samples.Length % sizeof(short) != 0)
                throw new InvalidOperationException($"Invalid PCM format: {name}");

            int waveformPeak = 0;
            for (int offset = 0; offset < samples.Length; offset += sizeof(short))
                waveformPeak = Math.Max(waveformPeak, Math.Abs((int)BinaryPrimitives.ReadInt16LittleEndian(samples.AsSpan(offset, sizeof(short)))));
            if (waveformPeak is 0 or >= short.MaxValue)
                throw new InvalidOperationException($"Silent or clipped waveform: {name}, peak={waveformPeak}");
            maximum = Math.Max(maximum, waveformPeak);
        }
        return maximum;
    }
}

using Cultivation.Domain;
using Godot;

namespace Cultivation.Presentation;

public partial class DemoSoundscape : Node
{
    internal const string GroupName = "playable_demo_sound";
    private const int Rate = 16000;
    private readonly AudioStreamPlayer music = new();
    private readonly AudioStreamPlayer environment = new();
    private readonly AudioStreamPlayer effects = new();
    private AudioStreamWav click = null!, work = null!, battle = null!, notice = null!;
    private AudioStreamWav technique = null!, earthStep = null!, protection = null!, medicine = null!;
    private object? session;
    private string? listener;
    private long lastEvent;
    private int productionCount, ledgerCount;
    private bool outdoors;
    public bool Muted { get; private set; }

    public override void _Ready()
    {
        AddToGroup(GroupName);
        foreach (var player in new[]{music,environment,effects}) AddChild(player);
        double[] melody = [293.66, 369.99, 440, 493.88, 440, 369.99, 329.63, 293.66,
            246.94, 293.66, 329.63, 440, 369.99, 329.63, 293.66, 0];
        music.Stream = Wave(16,true,t =>
        {
            double note = melody[(int)t];
            return note==0 ? 0 : Pluck(note,t%1) + .25*Pluck(note/2,t%1);
        });
        environment.Stream = Wave(5,true,t =>
        {
            double phase=t%2.5;
            return phase<.22 ? Math.Sin(Math.PI*phase/.22)*Math.Sin(2*Math.PI*(1480*phase+700*phase*phase)) : 0;
        });
        click=Wave(.10,false,t=>Pluck(740,t)*Math.Exp(-35*t));
        work=Wave(.33,false,t=>Pluck(240,t)+ (t>.13 ? .6*Pluck(360,t-.13) : 0));
        battle=Wave(.22,false,t=>Math.Sin(2*Math.PI*(180*t-220*t*t))*Math.Exp(-17*t));
        technique = Wave(.38, false, t => Pluck(440, t) + (t > .07 ? .7 * Pluck(660, t - .07) : 0));
        earthStep = Wave(.28, false, t => Math.Sin(2 * Math.PI * (290 * t - 340 * t * t)) * Math.Exp(-9 * t));
        protection = Wave(.40, false, t => Pluck(330, t) + .65 * Pluck(495, t));
        medicine = Wave(.33, false, t => Pluck(520, t) + (t > .11 ? .55 * Pluck(390, t - .11) : 0));
        notice=Wave(.54,false,t=>Pluck(587,t)+(t>.20 ? Pluck(880,t-.20) : 0));
        music.VolumeDb=-19; environment.VolumeDb=-28; effects.VolumeDb=-15;
        music.Play();
    }

    private static double Pluck(double hz,double t) =>
        (1-Math.Exp(-95*t))*Math.Exp(-5*t)*(Math.Sin(2*Math.PI*hz*t)+.32*Math.Sin(4*Math.PI*hz*t));

    private static AudioStreamWav Wave(double duration,bool loop,Func<double,double> sample)
    {
        int count=(int)(duration*Rate);
        var pcm=new byte[count*2];
        for(int i=0;i<count;i++)
        {
            double fade=Math.Min(1,Math.Min(i,count-1-i)/(Rate*.012));
            short value=(short)Math.Clamp(14000*sample((double)i/Rate)*fade,short.MinValue,short.MaxValue);
            pcm[2*i]=(byte)value;
            pcm[2*i+1]=(byte)(value>>8);
        }
        return new AudioStreamWav {Format=AudioStreamWav.FormatEnum.Format16Bits, MixRate=Rate, Data=pcm,
            LoopMode=loop ? AudioStreamWav.LoopModeEnum.Forward : AudioStreamWav.LoopModeEnum.Disabled, LoopEnd=count};
    }

    public void ToggleMute()
    {
        Muted=!Muted;
        if(Muted){music.Stop();environment.Stop();effects.Stop();}
        else {music.Play();if(outdoors) environment.Play();}
    }

    public void Operate() => Play(click);

    private void Play(AudioStreamWav cue)
    {
        if(Muted) return;
        effects.Stream=cue;
        effects.Play();
    }

    public void Observe(WorldState world,object engine)
    {
        var actor=world.Characters.FirstOrDefault(a=>a.Id==world.ControlledCharacterId);
        if(actor is null) return;
        bool playable=world.Characters.Any(character=>character.DemoRole is not null);
        bool nextOutdoors=playable && actor.DemoLocationId is "grove" or "dungeon";
        if(nextOutdoors!=outdoors)
        {
            outdoors=nextOutdoors;
            if(outdoors && !Muted) environment.Play(); else environment.Stop();
        }
        long latest=world.Events.LastOrDefault()?.Sequence ?? 0;
        int produced=world.LifeSystem?.Receipts.Count ?? 0;
        if(ReferenceEquals(session,engine) && listener==actor.Id && latest>=lastEvent && playable)
        {
            var combatCue = world.BoardBattle is {} board && board.Fighters.Any(f => f.ActorId == actor.Id)
                ? RecentBattleCue(world.Events, board.Id, actor.Id) : null;
            bool working=world.LifeSystem?.Receipts.Skip(productionCount).Any(r=>r.ActorId==actor.Id)==true ||
                world.Ledger.Skip(ledgerCount).Any(e=>e.To==actor.Id && e.Reason is "Gathered" or "SectHerbsGathered" or "WildFoodGathered");
            if(combatCue is not null) Play(combatCue);
            else if(working) Play(work);
            else if(latest>lastEvent && world.Notifications.FindLastIndex(n=>n.EventSequence>lastEvent && n.RecipientId==actor.Id)>=0) Play(notice);
        }
        session=engine; listener=actor.Id; lastEvent=latest; productionCount=produced; ledgerCount=world.Ledger.Count;
    }

    private AudioStreamWav? RecentBattleCue(List<WorldEvent> events, string battleId, string actorId)
    {
        AudioStreamWav? attack = null;
        for (int index = events.Count - 1; index >= 0 && events[index].Sequence > lastEvent; index--)
        {
            var entry = events[index];
            if (entry.Kind == "MedicineUsed" && entry.Detail == $"{actorId}:bleeding-powder") return medicine;
            if (entry.ActionId != battleId) continue;
            switch (entry.Kind)
            {
                case "BoardEarthStepUsed": return earthStep;
                case "BoardReinforced": return protection;
                case "BoardTechniqueUsed":
                case "BoardElementImbued":
                case "BoardChannelAttack": return technique;
                case "BoardAttacked": attack = battle; break;
            }
        }
        return attack;
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using RDR2Coop.Net;

// Optional game-less inventory and timed interaction with the same support messages as an RDR2 peer.
sealed class BotSupport
{
    readonly ServerLink _link;
    readonly Func<byte, PlayerState?> _state;
    readonly Action _revive;
    readonly ReviveClock _incoming = new ReviveClock();
    readonly SupplyExchange _supplies;
    byte _target, _ackTo;
    ulong _token, _ackToken;
    Vec3 _helperAt, _start;
    long _began, _nextBeat, _ackUntil;
    public long LastReviveMs { get; private set; }
    public int Tonics { get; private set; } = 1;
    public int Ammo { get; private set; } = 1;
    public byte Partner => _target != 0 ? _target : _incoming.Helper;
    static ulong Token() => BitConverter.ToUInt64(Guid.NewGuid().ToByteArray(), 0) | 1UL;
    public BotSupport(ServerLink link, Func<byte, PlayerState?> state, Action revive)
    { _link = link; _state = state; _revive = revive; _supplies = new SupplyExchange(link.MyId, Token); }

    bool Near(byte helper, byte patient, bool revive)
    {
        var h = _state(helper); var p = _state(patient);
        return h.HasValue && p.HasValue && SupportRules.Nearby(h.Value, p.Value, revive)
            && (revive || (h.Value.Velocity.Length < 1.2f && p.Value.Velocity.Length < 1.2f));
    }
    bool Steady(byte helper, Vec3 start)
    { var p = _state(helper); return p.HasValue && SupportRules.Steady(p.Value, start); }
    void Send(SupplyExchange.Message? m)
    { if (m.HasValue) _link.SendNotice(m.Value.To, NoticeKind.TeamSupport, m.Value.Text); }
    void Signal(byte to, char kind, ulong token) => _link.SendNotice(to, NoticeKind.TeamSupport, SupportRules.Revive(to, kind, token));

    public bool Begin(byte patient, long now)
    {
        if (_target != 0 || !_supplies.Modern(patient) || !Near(_link.MyId, patient, true)) return false;
        _target = patient; _began = _nextBeat = now; _token = Token(); _start = _state(_link.MyId).Value.Position; return true;
    }
    public bool Offer(byte peer, SupportItem item, long now)
    {
        if ((item == SupportItem.Ammo ? Ammo : Tonics) <= 0) return false;
        var offer = _supplies.Offer(peer, item, Near(_link.MyId, peer, false), now);
        Send(offer); return offer.HasValue;
    }
    public void Tick(long now)
    {
        foreach (var packet in _supplies.Tick(_link.Roster.Select(p => p.Id), now)) Send(packet);
        byte helper = _incoming.Helper;
        if (helper != 0) _incoming.Tick(Near(helper, _link.MyId, true) && Steady(helper, _helperAt), now);
        if (_target == 0) return;
        long age = now - _began;
        if (!Steady(_link.MyId, _start) || age > SupportRules.ReviveMs + 1600 || (age < SupportRules.ReviveMs && !Near(_link.MyId, _target, true)))
        { Signal(_target, 'X', _token); _target = 0; return; }
        if (now >= _nextBeat) { Signal(_target, age < SupportRules.ReviveMs ? 'B' : 'F', _token); _nextBeat = now + 220; }
    }
    public void Receive(byte from, string text, long now)
    {
        if (from == _link.MyId || !_link.Roster.Any(p => p.Id == from)) return;
        if (!SupportRules.ReadRevive(text, _link.MyId, out char kind, out ulong token))
        {
            Send(_supplies.Receive(from, text, Near(_link.MyId, from, false), item =>
            {
                if (item == SupportItem.Tonic && Tonics > 0) { Tonics--; return true; }
                if (item == SupportItem.Ammo && Ammo > 0) { Ammo--; return true; }
                return false;
            }, item => { if (item == SupportItem.Tonic) Tonics++; else Ammo++; return true; }, now));
            return;
        }
        if (kind == 'A')
        {
            if (from == _target && token == _token && now - _began >= SupportRules.ReviveMs) { LastReviveMs = now - _began; _target = 0; }
            return;
        }
        if (kind == 'F' && from == _ackTo && token == _ackToken && now <= _ackUntil) { Signal(from, 'A', token); return; }
        bool near = Near(from, _link.MyId, true);
        if (_incoming.Helper == 0 && kind == 'B' && near) _helperAt = _state(from).Value.Position;
        if (!_incoming.Observe(from, token, kind, near && Steady(from, _helperAt), now)) return;
        LastReviveMs = now - _incoming.Started; _revive(); _ackTo = from; _ackToken = token; _ackUntil = now + 2500;
        Signal(from, 'A', token);
    }
}

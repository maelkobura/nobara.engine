// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Context;
using Nobara.Core;

namespace Nobara.Network.Tests.Samples;

/// <summary>What a farmer receives first when the silo opens: its capacity.</summary>
[NetSerializable]
internal partial struct SiloState
{
    [NetRange(0, 100_000)]
    public int Capacity;
}

/// <summary>A change of the silo: the new stock of one crop.</summary>
[NetSerializable]
internal partial struct StockChanged
{
    public Crop Crop;

    [NetRange(0, 100_000)]
    public int Stock;
}

/// <summary>A farmer asks to take some of a crop out of the silo.</summary>
[NetSerializable]
internal partial struct Withdraw
{
    public Crop Crop;

    // At most a full trailer.
    [NetRange(1, 500)]
    public int Amount;
}

/// <summary>
/// The shared silo of a fictional farming game, as the guide "Replicate an
/// object outside the ECS" shows it: the server sends its stock to the
/// farmers who open it, and checks what they take out.
/// </summary>
internal sealed class Silo : IReplicatedObjectReceiver<SiloState, StockChanged>
{
    private readonly INetworkObjects _objects;
    private readonly ReplicatedObjectType<SiloState, StockChanged> _type;
    private readonly ObjectIntentType<Withdraw> _withdraw;
    private readonly Dictionary<NetworkConnection, ObjectSubscription> _visitors = [];
    private readonly int[] _stock = new int[3];
    private ReplicatedObject<SiloState, StockChanged>? _silo;
    private ReplicatedObjectId _held;

    /// <summary>Declares the silo and its intents, and plugs the side of the context; called when the module initializes.</summary>
    public Silo(ModuleContext context)
    {
        _objects = context.Resolve<INetwork>().Objects;

        // Client and server declare the same types, with the same arguments.
        _type = _objects.Declare<SiloState, StockChanged>("farm.silo");
        _withdraw = _objects.DeclareIntent<Withdraw>(_type, "farm.withdraw", new MessageRate(2, 5));

        if (context.Side == Side.Server)
        {
            _objects.HandleIntents(context, _withdraw, OnWithdraw);

            // The silo belongs to the world: it is created with each session, and nNetwork disposes it at the end.
            context.Resolve<IWorldSessions>().SubscribeStarted(context, _ =>
                _silo = _objects.Create(context, _type, WriteState));
        }
        else
        {
            _objects.Receive(context, _type, this);
        }
    }

    /// <summary>Gets the stock as this side knows it, by crop.</summary>
    public IReadOnlyList<int> Stock => _stock;

    /// <summary>Gets the answers to the withdrawals of this client, in order.</summary>
    public List<bool> Answers { get; } = [];

    /// <summary>On the server, fills the silo with a crop; the farmers who opened it see the new stock.</summary>
    public void Store(Crop crop, int amount)
    {
        _stock[(int)crop] += amount;
        _silo!.Publish(new StockChanged { Crop = crop, Stock = _stock[(int)crop] });
    }

    /// <summary>On the server, a farmer opens the silo: it receives the stock, then each change.</summary>
    public void Open(NetworkConnection farmer)
    {
        // One visit per farmer: a second handle would keep the farmer subscribed after Close.
        if (!_visitors.ContainsKey(farmer))
        {
            _visitors.Add(farmer, _silo!.Subscribe(farmer));
        }
    }

    /// <summary>On the server, a farmer closes the silo: it hears the end, and receives nothing more.</summary>
    public void Close(NetworkConnection farmer)
    {
        if (_visitors.Remove(farmer, out ObjectSubscription? visit))
        {
            visit.Dispose();
        }
    }

    /// <summary>On a client, asks to take some of a crop out of the silo it holds.</summary>
    public uint Take(Crop crop, int amount) =>
        _objects.SendIntent(_withdraw, _held, new Withdraw { Crop = crop, Amount = amount });

    /// <inheritdoc/>
    public void OnSubscribed(ReplicatedObjectId id, in SiloState state)
    {
        _held = id;
        Array.Clear(_stock);
    }

    /// <inheritdoc/>
    public void OnChanged(ReplicatedObjectId id, in StockChanged change) => _stock[(int)change.Crop] = change.Stock;

    /// <inheritdoc/>
    public void OnUnsubscribed(ReplicatedObjectId id) => _held = ReplicatedObjectId.None;

    /// <inheritdoc/>
    public void OnIntentSettled(ReplicatedObjectId id, uint request, bool accepted) => Answers.Add(accepted);

    // On the server, for each farmer who opens the silo: the capacity, then one change per crop in stock.
    private SiloState WriteState(ReplicatedObject<SiloState, StockChanged> silo, InitialChanges<StockChanged> changes)
    {
        for (int crop = 0; crop < _stock.Length; crop++)
        {
            if (_stock[crop] > 0)
            {
                changes.Add(new StockChanged { Crop = (Crop)crop, Stock = _stock[crop] });
            }
        }

        return new SiloState { Capacity = 10_000 };
    }

    // On the server: the farmer has the silo open, and the intent decodes; the rules of the game remain.
    private bool OnWithdraw(NetworkConnection farmer, ReplicatedObject silo, in Withdraw intent)
    {
        int crop = (int)intent.Crop;
        if (_stock[crop] < intent.Amount)
        {
            return false;
        }

        Store(intent.Crop, -intent.Amount);
        return true;
    }
}

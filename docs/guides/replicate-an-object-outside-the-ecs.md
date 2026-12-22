# Replicate an object outside the ECS

This guide builds the shared silo of a fictional farming game: the server
sends its stock to the farmers who open it, and checks what they take out.
The silo is not an entity: like an inventory, a quest, or a group, it lives
outside the ECS, and only the players who look at it need it. The code
excerpts come from `src/nNetwork/Nobara.Network.Tests/Samples/Silo.cs`, which
the tests of nNetwork compile and run with a server and a client on UDP.

Prerequisites:

- a module with a dependency on `nobara.network`, declared on both sides, so
  that client and server run the same code;
- the state, the change, and the intents as
  [serializable structs](make-a-type-serializable.md).

## 1. Write the structs

A replicated object has a state, sent once to each new subscriber, and a
change, sent after it. The state holds what does not fit a change, here the
capacity of the silo:

```csharp
[NetSerializable]
internal partial struct SiloState
{
    [NetRange(0, 100_000)]
    public int Capacity;
}
```

A change carries one piece of the object, so that an object of any size
travels as a list of changes: here, the stock of one crop.

```csharp
[NetSerializable]
internal partial struct StockChanged
{
    public Crop Crop;

    [NetRange(0, 100_000)]
    public int Stock;
}
```

An intent is what a client asks for. Its encodings bound what a client can
send: here, at most a full trailer.

```csharp
[NetSerializable]
internal partial struct Withdraw
{
    public Crop Crop;

    // At most a full trailer.
    [NetRange(1, 500)]
    public int Amount;
}
```

## 2. Declare the types

When the module initializes, declare the type of object and its intents on
both sides, with the same arguments. The names identify them on the wire, so
prefix them with the short name of the module. An intent type is a message
type: its name shares their names, and it has a rate.

```csharp
// Client and server declare the same types, with the same arguments.
_type = _objects.Declare<SiloState, StockChanged>("farm.silo");
_withdraw = _objects.DeclareIntent<Withdraw>(_type, "farm.withdraw", new MessageRate(2, 5));
```

`_objects` is `context.Resolve<INetwork>().Objects`.

## 3. Create the object on the server

The server creates the object with a writer of its initial state. The
writer runs each time a connection subscribes: it returns the state, and
adds the changes that rebuild the object from nothing.

```csharp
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
```

The silo belongs to the world, so the server creates it when the session of
the world starts. nNetwork disposes the objects still alive when the session
ends; an object that goes earlier, such as the inventory of a broken chest,
is disposed by its module with `Dispose`.

```csharp
// The silo belongs to the world: it is created with each session, and nNetwork disposes it at the end.
context.Resolve<IWorldSessions>().SubscribeStarted(context, _ =>
    _silo = _objects.Create(context, _type, WriteState));
```

## 4. Subscribe the farmers and publish the changes

`Subscribe` writes the initial state for the connection at once, and returns
a handle; dispose it to unsubscribe, and the client hears the end. A
connection may hold several handles on the same object, such as the owner of
an inventory who also opens it as a container: it stays subscribed until the
last one goes, and receives a single state. A connection that closes loses
its subscriptions.

```csharp
public void Open(NetworkConnection farmer)
{
    // One visit per farmer: a second handle would keep the farmer subscribed after Close.
    if (!_visitors.ContainsKey(farmer))
    {
        _visitors.Add(farmer, _silo!.Subscribe(farmer));
    }
}
```

Then every change the server makes goes through `Publish`. The subscribers
receive the changes in the order they were published, after their state,
on the reliable channel `Messages`. The changes of a frame leave together at
its end, written once for every subscriber; an object without subscribers
sends nothing, and publishing allocates nothing.

```csharp
_stock[(int)crop] += amount;
_silo!.Publish(new StockChanged { Crop = crop, Stock = _stock[(int)crop] });
```

## 5. Receive the object on the client

The client sets one receiver per type. It hears the state, then each
change, and the end of the subscription, which also comes when the
connection closes or the session ends: free what the object held then.

```csharp
public void OnSubscribed(ReplicatedObjectId id, in SiloState state)
{
    _held = id;
    Array.Clear(_stock);
}

public void OnChanged(ReplicatedObjectId id, in StockChanged change) => _stock[(int)change.Crop] = change.Stock;

public void OnUnsubscribed(ReplicatedObjectId id) => _held = ReplicatedObjectId.None;
```

The receiver is set with `_objects.Receive(context, _type, this)`.

## 6. Send intents and validate them

A client never changes the object: it sends an intent on an object it holds.
`SendIntent` returns the number of the request, or 0 when nothing was sent.

```csharp
public uint Take(Crop crop, int amount) =>
    _objects.SendIntent(_withdraw, _held, new Withdraw { Crop = crop, Amount = amount });
```

On the server, one handler per intent type validates it. Before it runs,
nNetwork has checked that the intent decodes, within its rate, and that the
client is a subscriber of the object; what remains is the rules of the game.
The handler applies an accepted intent by publishing changes, and returns
whether it accepted it:

```csharp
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
```

The handler is set with `_objects.HandleIntents(context, _withdraw, OnWithdraw)`.
An intent without a handler, or on an object the client no longer holds, is
refused. An intent that does not decode, or comes faster than the rate of its
type, is rejected and counted against the connection, like any message, and
refused too: the client hears an answer to each intent it sends.

The client then hears the settlement, accepted or refused, through
`OnIntentSettled`, after the changes the intent made. Nothing changes on the
client before: the object shows what the server publishes.

The messages of one frame of the server may arrive over several frames of
the client. A receiver that shows several objects together implements
`OnFrameReceived`, called once all of them were heard, and applies them
there.

## Content of a variable size

The state, the changes, and the intents are structs whose size is known in
advance. When an object holds text or lists, declare it with `DeclareBytes`
and its intents with `DeclareByteIntent`: the module writes and reads blocks
of bytes itself, and the rest of this guide applies. See [byte
objects](../../src/nNetwork/README.md#byte-objects).

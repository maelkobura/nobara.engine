# Send a message between client and server

This guide builds the market of a fictional farming game: a client asks the
server to buy some of a crop, and the server tells every client the new
price. The code excerpts come from
`src/nNetwork/Nobara.Network.Tests/Samples/Market.cs`, which the tests of
nNetwork compile and run with a server and a client on UDP.

Prerequisites:

- a module with a dependency on `nobara.network`, declared on both sides, so
  that client and server run the same code;
- the messages as [serializable structs](make-a-type-serializable.md).

## 1. Write the messages

A message is a serializable struct. Its encodings bound what a client can
send: here, at most a full tank.

```csharp
[NetSerializable]
internal partial struct SellRequest
{
    public Crop Crop;

    // At most a full tank.
    [NetRange(1, 1000)]
    public int Amount;
}
```

The other message carries the price, quantized to the cent:

```csharp
[NetSerializable]
internal partial struct PriceChanged
{
    public Crop Crop;

    // The price of a unit, to the cent.
    [NetQuantize(0f, 100f, 0.01f)]
    public float Price;
}
```

## 2. Declare the message types

When the module initializes, resolve `INetwork` and declare each type with a
name, a channel, and a direction. Client and server declare the same types
with the same arguments; the name identifies the type on the wire, so prefix
it with the short name of the module.

```csharp
_network = context.Resolve<INetwork>();

// Clients send at most 2 requests per second, with bursts of 5.
_sell = _network.Declare<SellRequest>("farm.sell", NetworkChannel.Messages, MessageDirection.ClientToServer, new MessageRate(2, 5));
_priceChanged = _network.Declare<PriceChanged>("farm.priceChanged", NetworkChannel.Messages, MessageDirection.ServerToClient);
```

`NetworkChannel.Messages` is reliable and ordered: every message arrives
once, in order. `NetworkChannel.UnreliableMessages` suits a message whose
next copy replaces it, such as a cursor position: it may be lost, and fits
in one packet. The rate applies to what one client sends; without it, a type
accepts 30 messages per second with bursts of 60.

## 3. Subscribe the handlers

Each side subscribes the handlers of the messages it receives. They run on
the loop thread, in the phase `Input`. `Subscribe` returns a handle; dispose
it to remove the handler before the end of the context, which the market
does not need:

```csharp
if (context.Side == Side.Server)
{
    _network.Subscribe(context, _sell, OnSell);
}
else
{
    _network.Subscribe(context, _priceChanged, OnPriceChanged);
}
```

Before a handler of the server runs, nNetwork has checked that the message
comes from a client, on its channel, no longer than its type allows, within
its rate, and that it decodes: `Amount` is between 1 and 1000. What remains
is the rules of the game:

```csharp
// On the server: the request is decoded, its bounds and its rate checked; the rules of the game remain.
private void OnSell(NetworkConnection client, in SellRequest request)
{
    int crop = (int)request.Crop;
    _prices[crop] = MathF.Max(0.5f, _prices[crop] - (request.Amount * 0.001f));
    _network.SendToAll(_priceChanged, new PriceChanged { Crop = request.Crop, Price = _prices[crop] });
}
```

A message that fails a check is rejected, counted on the connection, and
logged; a client that sends too many is disconnected (`network.rejectionLimit`).

## 4. Send

A client sends to its server, the only connection it has:

```csharp
NetworkConnection server = _network.Connections[0];
return _network.Send(server, _sell, new SellRequest { Crop = crop, Amount = amount });
```

A server sends to one client with `Send`, or to every client with
`SendToAll`. Sending writes the message at once, without allocating, and
queues it; the messages of a frame leave together in the phase
`PostSimulation`, grouped into packets of about 1,200 bytes.

## 5. Listen and connect

Whoever starts the session, a menu or a test, tells the server to listen and
the client to connect: `Listen()` opens UDP on the configuration keys
`network.address` and `network.port` (24600 by default), and
`Connect("192.0.2.10:24600")` reaches a server. A server may also listen
with a transport of an extension, such as memory for the player who hosts the
game.

`SubscribeConnections` tells a module when a connection opens or closes, and
why. `Stop` ends the session on either side.

## Payloads of a variable size

A serializable struct has no string or collection, so its size is known in
advance. For a payload whose size varies, such as a serialized chunk,
declare a byte message type with `DeclareBytes`: the same name, channel,
direction, and rate, plus the largest payload in bytes, up to 64 KiB on a
reliable channel. `Send` and `SendToAll` then take a `ReadOnlySpan<byte>`,
copied into the queue without allocating, and the handler receives the bytes
as a `ReadOnlySpan<byte>` valid during the call only: the module encodes and
decodes them itself, and copies what it keeps. A server checks them like any
other message, their length against the declared size included.

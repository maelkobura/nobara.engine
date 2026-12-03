// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Nobara.Core;

namespace Nobara.Network.Tests.Samples;

/// <summary>A farmer asks the market to buy some of a crop.</summary>
[NetSerializable]
internal partial struct SellRequest
{
    public Crop Crop;

    // At most a full tank.
    [NetRange(1, 1000)]
    public int Amount;
}

/// <summary>The market tells every farmer the new price of a crop.</summary>
[NetSerializable]
internal partial struct PriceChanged
{
    public Crop Crop;

    // The price of a unit, to the cent.
    [NetQuantize(0f, 100f, 0.01f)]
    public float Price;
}

/// <summary>
/// The market of a fictional farming game, as the guide "Send a message
/// between client and server" shows it: clients sell crops, and the server
/// tells every client the new price.
/// </summary>
internal sealed class Market
{
    private readonly INetwork _network;
    private readonly MessageType<SellRequest> _sell;
    private readonly MessageType<PriceChanged> _priceChanged;
    private readonly float[] _prices = [2f, 3f, 1.5f];

    /// <summary>Declares the messages of the market and subscribes the handlers of its side; called when the module initializes.</summary>
    public Market(ModuleContext context)
    {
        _network = context.Resolve<INetwork>();

        // Clients send at most 2 requests per second, with bursts of 5.
        _sell = _network.Declare<SellRequest>("farm.sell", NetworkChannel.Messages, MessageDirection.ClientToServer, new MessageRate(2, 5));
        _priceChanged = _network.Declare<PriceChanged>("farm.priceChanged", NetworkChannel.Messages, MessageDirection.ServerToClient);

        if (context.Side == Side.Server)
        {
            _network.Subscribe(context, _sell, OnSell);
        }
        else
        {
            _network.Subscribe(context, _priceChanged, OnPriceChanged);
        }
    }

    /// <summary>Gets the prices as this side knows them, by crop.</summary>
    public IReadOnlyList<float> Prices => _prices;

    /// <summary>On a client, asks the server to buy some of a crop.</summary>
    public bool Sell(Crop crop, int amount)
    {
        NetworkConnection server = _network.Connections[0];
        return _network.Send(server, _sell, new SellRequest { Crop = crop, Amount = amount });
    }

    // On the server: the request is decoded, its bounds and its rate checked; the rules of the game remain.
    private void OnSell(NetworkConnection client, in SellRequest request)
    {
        int crop = (int)request.Crop;
        _prices[crop] = MathF.Max(0.5f, _prices[crop] - (request.Amount * 0.001f));
        _network.SendToAll(_priceChanged, new PriceChanged { Crop = request.Crop, Price = _prices[crop] });
    }

    // On a client: the price the server computed.
    private void OnPriceChanged(NetworkConnection server, in PriceChanged change) => _prices[(int)change.Crop] = change.Price;
}

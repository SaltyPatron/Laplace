using System.Diagnostics.Metrics;

namespace Laplace.Endpoints.OpenAICompat;

internal static class PoolSnapshot
{
    internal sealed class Sample
    {
        public long? Used { get; set; }
        public long? Idle { get; set; }
        public long? Maximum { get; set; }
        public long? Waiting { get; set; }
    }

    // Read observable gauges without renting a connection. Never return pool tags,
    // which can contain connection strings. Meters distinguish identically named pools.
    internal static Sample[] Read()
    {
        const string prefix = "db.client.connection.";
        var pools = new Dictionary<(Meter, string), Sample>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, target) =>
        {
            if (instrument.Meter.Name == "Npgsql" && instrument.IsObservable &&
                instrument.Name is prefix + "count" or prefix + "max" or prefix + "npgsql.pending_requests")
                target.EnableMeasurementEvents(instrument);
        };
        void Capture(Instrument instrument, long value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
        {
            string name = "", state = "";
            foreach (var tag in tags)
            {
                if (tag.Key == prefix + "pool.name") name = tag.Value as string ?? "";
                if (tag.Key == prefix + "state") state = tag.Value as string ?? "";
            }
            var key = (instrument.Meter, name);
            if (!pools.TryGetValue(key, out var sample)) pools[key] = sample = new Sample();
            switch (instrument.Name)
            {
                case prefix + "max": sample.Maximum = value; break;
                case prefix + "count" when state == "used": sample.Used = value; break;
                case prefix + "count" when state == "idle": sample.Idle = value; break;
                case prefix + "npgsql.pending_requests": sample.Waiting = value; break;
            }
        }
        listener.SetMeasurementEventCallback<int>((i, v, t, _) => Capture(i, v, t));
        listener.SetMeasurementEventCallback<long>((i, v, t, _) => Capture(i, v, t));
        listener.Start();
        listener.RecordObservableInstruments();
        return pools.Values.ToArray();
    }
}

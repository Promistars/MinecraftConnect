using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

partial class MinecraftConnect
{
    // Policy is fetched outside the game loop. No account balance or provider
    // credentials leave the server. The existing TLS pin applies to every relay.
    static class RoutePolicy
    {
        sealed class Snapshot
        {
            public readonly Dictionary<Route,Uri> Targets = new Dictionary<Route,Uri>();
            public readonly Dictionary<Route,string> States = new Dictionary<Route,string>();
        }
        static volatile Snapshot active = new Snapshot();
        static int started;

        public static Uri Target(Route r)
        {
            Uri uri;
            return r.Address ?? (active.Targets.TryGetValue(r,out uri) ? uri : null);
        }
        public static string State(Route r)
        {
            string state;
            return active.States.TryGetValue(r,out state) ? state : "unknown";
        }
        public static bool Allowed(Route r)
        {
            if (r==campus || r==cloud) return true;
            string state=State(r);
            return Target(r)!=null && state!="off" && state!="pending";
        }
        public static double Penalty(Route r)
        {
            if (r==campus) return -18;
            switch(State(r))
            {
                case "reserve": return 115;
                case "low": return 42;
                default: return 0;
            }
        }
        public static bool Save(Route r)
        {
            string state=State(r);
            return state=="reserve" || state=="low";
        }
        public static void Apply(string json)
        {
            var obj=new JavaScriptSerializer {MaxJsonLength=4096}
                .Deserialize<Dictionary<string,Dictionary<string,string>>>(json);
            var next=new Snapshot();
            foreach (Route r in routes)
            {
                if (r==campus || r==cloud) continue;
                string pool=(r==sakura || r==openFrp) ? r.Name : "ME Frp";
                string state=obj["states"][pool];
                if (state!="off" && state!="pending" && state!="low" && state!="reserve" &&
                    state!="normal" && state!="unknown") throw new InvalidDataException();
                next.States[r]=state;
                if (r.Address!=null || state=="pending") continue;
                string host=obj["addresses"][pool];
                if (!System.Text.RegularExpressions.Regex.IsMatch(host,@"\A[a-zA-Z0-9.-]{1,253}:[1-9][0-9]{0,4}\z"))
                    throw new InvalidDataException();
                var uri=new Uri("tcp://"+host);
                if (uri.IsLoopback || uri.Port<=0) throw new InvalidDataException();
                next.Targets[r]=uri;
            }
            active=next;
        }
        public static void Start()
        {
            if(Interlocked.Exchange(ref started,1)!=0)return;
            Task.Run(async delegate {
                while(true)
                {
                    bool ok=false;
                    try
                    {
                        var request=(HttpWebRequest)WebRequest.Create("https://mc.example.com/mc?routes=policy");
                        request.Method="POST";
                        request.ContentLength=0;
                        request.AllowAutoRedirect=false;
                        request.UserAgent="FriendsMC-MinecraftConnect/"+Build;
                        request.Headers[HttpRequestHeader.Authorization]="Bearer "+token;
                        request.Timeout=request.ReadWriteTimeout=6500;
                        using(var response=(HttpWebResponse)request.GetResponse())
                        using(var reader=new StreamReader(response.GetResponseStream(),Encoding.UTF8))
                        {
                            if (response.StatusCode!=HttpStatusCode.OK) throw new InvalidDataException();
                            char[] data=new char[4097];
                            int count=reader.ReadBlock(data,0,data.Length);
                            if(count==data.Length) throw new InvalidDataException();
                            Apply(new string(data,0,count));
                            ok=true;
                        }
                    }
                    catch(Exception) { /* Keep the last usable policy; the game must stay connected. */ }
                    await Task.Delay(ok?30000:15000);
                }
            });
        }
    }

    // Append only small value records on the routing thread. HTTP, retries and JSON
    // run on one background worker, independent of the lifetime of a game connection.
    sealed class RouteHistory
    {
        const int MaxBatches = 60;
        const int MaxAgeMs = 600000;
        static readonly object queueLock = new object();
        static readonly Queue<Batch> queue = new Queue<Batch>();
        static bool working;
        static readonly Uri endpoint = new Uri("https://mc.example.com/mc?routes=report");
        readonly string session = Guid.NewGuid().ToString("N");
        readonly System.Diagnostics.Stopwatch clock;
        List<object[]> events = new List<object[]>();
        long nextBatch = 10000;
        int batch;

        sealed class Batch
        {
            public string Session;
            public int Number;
            public System.Diagnostics.Stopwatch Clock;
            public List<object[]> Events;
        }

        public RouteHistory(System.Diagnostics.Stopwatch sessionClock)
        {
            clock = sessionClock;
        }

        public void Add(params object[] record)
        {
            // Leave room for one meter event per route and the closing event.
            bool important = (string)record[1]=="bytes" || (string)record[1]=="end";
            if (events.Count < (important ? 400 : 400-routes.Length-1)) events.Add(record);
        }

        public void Flush(long elapsed, bool final)
        {
            // Ignore short multiplayer list queries.
            if (elapsed < 3000 || (!final && elapsed < nextBatch) || events.Count == 0) return;
            nextBatch = elapsed + 10000;
            var part = new Batch { Session = session, Clock = clock, Number = ++batch, Events = events };
            events = new List<object[]>();
            lock (queueLock)
            {
                if (queue.Count >= MaxBatches) queue.Dequeue();
                queue.Enqueue(part);
                if (working) return;
                working = true;
                Task.Run((Func<Task>)Drain);
            }
        }

        static bool Upload(Batch part)
        {
            long age = part.Clock.ElapsedMilliseconds;
            if (age - (long)part.Events[0][0] > MaxAgeMs) return true;
            var payload = new {
                session = part.Session, batch = part.Number, age = age,
                version = Build.ToString(), events = part.Events
            };
            byte[] body = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(payload));
            var request = (HttpWebRequest)WebRequest.Create(endpoint);
            request.Method = "POST";
            request.AllowAutoRedirect = false;
            request.ContentType = "application/json";
            request.ContentLength = body.Length;
            request.UserAgent = "FriendsMC-MinecraftConnect/" + Build;
            request.Headers[HttpRequestHeader.Authorization] = "Bearer " + token;
            request.Timeout = request.ReadWriteTimeout = 8000;
            using (var timeout = new CancellationTokenSource(9000))
            using (timeout.Token.Register(request.Abort))
            {
                using (var stream = request.GetRequestStream()) stream.Write(body, 0, body.Length);
                using (var response = (HttpWebResponse)request.GetResponse())
                    return response.StatusCode == HttpStatusCode.NoContent;
            }
        }

        static async Task Drain()
        {
            int backoff = 2;
            while (true)
            {
                Batch current;
                lock (queueLock)
                {
                    if (queue.Count == 0)
                    {
                        working = false;
                        return;
                    }
                    current = queue.Peek();
                }
                bool remove = false;
                try { remove = Upload(current); }
                catch (WebException ex)
                {
                    using (var response = ex.Response as HttpWebResponse)
                    {
                        if (response != null)
                            remove = response.StatusCode == HttpStatusCode.BadRequest ||
                                response.StatusCode == HttpStatusCode.Unauthorized ||
                                response.StatusCode == HttpStatusCode.RequestEntityTooLarge;
                    }
                }
                catch (Exception) { /* A diagnostic failure must never interrupt gameplay. */ }
                if (remove)
                {
                    lock (queueLock)
                        if (queue.Count != 0 && queue.Peek() == current) queue.Dequeue();
                    backoff = 2;
                    await Task.Delay(500);
                }
                else
                {
                    await Task.Delay(backoff * 1000);
                    backoff = Math.Min(30, backoff * 2);
                }
            }
        }
    }
}

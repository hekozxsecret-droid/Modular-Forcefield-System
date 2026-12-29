using System;
using System.Collections.Generic;
using Engine;
using Engine.Graphics;
using GameEntitySystem;

namespace Game
{
    // Data: 0 Projector, 1 Range, 2 Power, 3 Shock, 4 Cube shape
    public class ForcefieldBlock : CubeBlock
    {
        public const int Index = 905; // change if another mod uses it

        static readonly string[] Names = { "Forcefield Projector", "Range Module", "Power Module", "Shock Module", "Cube Module" };
        static readonly string[] Info =
        {
            "Emits a shield. Place modules directly against its faces.",
            "+3 blocks of radius.", "Stronger repulsion.", "Damages intruders.", "Turns the dome into a cube."
        };
        static readonly Color[] Tints =
        {
            new Color(0, 200, 255), new Color(80, 255, 120), new Color(255, 200, 40),
            new Color(255, 70, 70), new Color(190, 110, 255)
        };

        public ForcefieldBlock()
        {
            DefaultDisplayName = Names[0];
            DefaultCategory = "Electrics";
            DefaultTextureSlot = 1;
            IsPlaceable = true;
            IsCollidable = true;
            DigResilience = 3f;
            ExplosionResilience = 1000f;
            DefaultDropContent = Index;
            DefaultDropCount = 1;
        }

        static int Type(int value) => Math.Clamp(Terrain.ExtractData(value), 0, 4);

        public override IEnumerable<int> GetCreativeValues()
        {
            for (int i = 0; i < Names.Length; i++) yield return Terrain.MakeBlockValue(Index, 0, i);
        }

        public override string GetDisplayName(SubsystemTerrain terrain, int value) => Names[Type(value)];
        public override string GetDescription(int value) => Info[Type(value)];

        public override void GenerateTerrainVertices(BlockGeometryGenerator generator, TerrainGeometry geometry, int value, int x, int y, int z)
            => generator.GenerateCubeVertices(this, value, x, y, z, Tints[Type(value)], geometry.OpaqueSubsetsByFace);

        public override void DrawBlock(PrimitivesRenderer3D renderer, int value, Color color, float size, ref Matrix matrix, DrawBlockEnvironmentData data)
        {
            Color c = color * Tints[Type(value)];
            BlocksManager.DrawCubeBlock(renderer, value, new Vector3(size), ref matrix, c, c, data);
        }
    }

    public class ForcefieldLoader : ModLoader
    {
        public override void __ModInitialize() => ModsManager.RegisterHook("OnProjectLoaded", this);

        public override void OnProjectLoaded(Project project)
        {
            var controller = new ForcefieldController(project);
            project.FindSubsystem<SubsystemUpdate>(true).AddUpdateable(controller);
            project.FindSubsystem<SubsystemDrawing>(true).AddDrawable(controller);
        }
    }

    public class ForcefieldController : IUpdateable, IDrawable
    {
        struct Field
        {
            public Vector3 Center;
            public float Radius, Push;
            public int Shock;
            public bool Cube;

            public bool Contains(Vector3 p, out Vector3 n)
            {
                Vector3 d = p - Center;
                float ax = MathF.Abs(d.X), ay = MathF.Abs(d.Y), az = MathF.Abs(d.Z);
                if (Cube)
                {
                    n = ax >= ay && ax >= az ? new Vector3(MathF.Sign(d.X), 0, 0)
                      : ay >= az ? new Vector3(0, MathF.Sign(d.Y), 0)
                      : new Vector3(0, 0, MathF.Sign(d.Z));
                    return MathF.Max(ax, MathF.Max(ay, az)) < Radius;
                }
                float length = d.Length();
                n = length > 0.01f ? d / length : Vector3.UnitY;
                return length < Radius;
            }

            // Point on the shield surface; the cube is the sphere pushed outwards
            public Vector3 Surface(float lat, float lon)
            {
                var d = new Vector3(MathF.Cos(lat) * MathF.Cos(lon), MathF.Sin(lat), MathF.Cos(lat) * MathF.Sin(lon));
                if (Cube) d /= MathF.Max(MathF.Abs(d.X), MathF.Max(MathF.Abs(d.Y), MathF.Abs(d.Z)));
                return Center + d * Radius;
            }
        }

        readonly SubsystemTerrain m_terrain;
        readonly SubsystemBodies m_bodies;
        readonly SubsystemProjectiles m_projectiles;
        readonly SubsystemPlayers m_players;
        readonly SubsystemTime m_time;
        readonly PrimitivesRenderer3D m_renderer = new PrimitivesRenderer3D();
        readonly HashSet<Point3> m_projectors = new HashSet<Point3>();
        readonly List<Field> m_fields = new List<Field>();
        double m_nextScan;

        public UpdateOrder UpdateOrder => UpdateOrder.Default;
        public int[] DrawOrders => new[] { 300 };

        public ForcefieldController(Project project)
        {
            m_terrain = project.FindSubsystem<SubsystemTerrain>(true);
            m_bodies = project.FindSubsystem<SubsystemBodies>(true);
            m_projectiles = project.FindSubsystem<SubsystemProjectiles>(true);
            m_players = project.FindSubsystem<SubsystemPlayers>(true);
            m_time = project.FindSubsystem<SubsystemTime>(true);
        }

        int TypeAt(int x, int y, int z)
        {
            int value = m_terrain.Terrain.GetCellValue(x, y, z);
            return Terrain.ExtractContents(value) == ForcefieldBlock.Index ? Terrain.ExtractData(value) : -1;
        }

        void Scan()
        {
            foreach (ComponentPlayer player in m_players.ComponentPlayers)
            {
                Vector3 p = player.ComponentBody.Position;
                int px = (int)MathF.Floor(p.X), py = (int)MathF.Floor(p.Y), pz = (int)MathF.Floor(p.Z);
                for (int x = px - 16; x <= px + 16; x++)
                    for (int z = pz - 16; z <= pz + 16; z++)
                        for (int y = Math.Max(py - 12, 1); y <= Math.Min(py + 12, 254); y++)
                            if (TypeAt(x, y, z) == 0) m_projectors.Add(new Point3(x, y, z));
            }
        }

        public void Update(float dt)
        {
            if (m_time.GameTime >= m_nextScan)
            {
                m_nextScan = m_time.GameTime + 1.0;
                Scan();
            }
            m_projectors.RemoveWhere(p => TypeAt(p.X, p.Y, p.Z) != 0);
            m_fields.Clear();
            foreach (Point3 p in m_projectors)
            {
                int[] count = new int[5];
                int[] sides = { TypeAt(p.X + 1, p.Y, p.Z), TypeAt(p.X - 1, p.Y, p.Z), TypeAt(p.X, p.Y + 1, p.Z),
                                TypeAt(p.X, p.Y - 1, p.Z), TypeAt(p.X, p.Y, p.Z + 1), TypeAt(p.X, p.Y, p.Z - 1) };
                foreach (int type in sides)
                    if (type > 0 && type < 5) count[type]++;
                var field = new Field
                {
                    Center = new Vector3(p.X + 0.5f, p.Y + 0.5f, p.Z + 0.5f),
                    Radius = 4 + 3 * count[1],
                    Push = 6 + 4 * count[2],
                    Shock = count[3],
                    Cube = count[4] > 0
                };
                m_fields.Add(field);
                Apply(field, dt);
            }
        }

        void Apply(Field field, float dt)
        {
            foreach (ComponentBody body in m_bodies.Bodies)
            {
                if (body.Entity.FindComponent<ComponentPlayer>() != null) continue;
                if (!field.Contains(body.Position + new Vector3(0, body.BoxSize.Y / 2, 0), out Vector3 n)) continue;
                body.Velocity = n * field.Push;
                if (field.Shock > 0)
                    body.Entity.FindComponent<ComponentHealth>()?.Injure(0.08f * field.Shock * dt, null, false, "Forcefield");
            }
            // Only bounce shots coming in from outside, so you can shoot out
            foreach (Projectile shot in m_projectiles.Projectiles)
            {
                if (field.Contains(shot.Position, out _)) continue;
                if (!field.Contains(shot.Position + shot.Velocity * dt, out Vector3 n)) continue;
                float inward = Vector3.Dot(shot.Velocity, n);
                if (inward < 0) shot.Velocity -= 2 * inward * n;
            }
        }

        public void Draw(Camera camera, int drawOrder)
        {
            var faces = m_renderer.FlatBatch(0, DepthStencilState.DepthRead, RasterizerState.CullNoneScissor, BlendState.Additive);
            var lines = m_renderer.FlatBatch(1, DepthStencilState.DepthRead, null, BlendState.Additive);
            float t = (float)m_time.GameTime;
            const int Lat = 12, Lon = 24;
            foreach (Field f in m_fields)
            {
                Color color = f.Shock > 0 ? new Color(255, 80, 90) : new Color(60, 190, 255);
                for (int i = 0; i < Lat; i++)
                {
                    float a = -MathF.PI / 2 + MathF.PI * i / Lat, b = a + MathF.PI / Lat;
                    float wave = MathF.Pow(MathF.Max(0, MathF.Sin(t * 3 - i * 0.6f)), 6);
                    for (int j = 0; j < Lon; j++)
                    {
                        float c = 2 * MathF.PI * j / Lon, d = c + 2 * MathF.PI / Lon;
                        Vector3 p1 = f.Surface(a, c), p2 = f.Surface(a, d), p3 = f.Surface(b, d), p4 = f.Surface(b, c);
                        faces.QueueQuad(p1, p2, p3, p4, color * (0.05f + 0.18f * wave));
                        lines.QueueLine(p1, p2, color * (0.25f + 0.5f * wave));
                        if (j % 3 == 0) lines.QueueLine(p1, p4, color * 0.35f);
                    }
                }
            }
            m_renderer.Flush(camera.ViewProjectionMatrix);
        }
    }
}

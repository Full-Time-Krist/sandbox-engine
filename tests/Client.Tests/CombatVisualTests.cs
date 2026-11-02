using System.Numerics;
using Client.Rendering;
using Shared;
using Shared.Content;
using Shared.Entities;
using Shared.Protocol;

namespace Client.Tests;

public sealed class CombatVisualTests
{
    [Fact]
    public void HurtFlashes_DeathStopsTargeting_AndExpiresWithoutServerRemoval()
    {
        var entities = new ClientEntities();
        var mobs = GameContent.Load().Mobs;
        var id = new EntityId(2, 1);
        entities.Apply(new EntitySpawned(id, EntityKind.Mob, new Vector3d(2, 0, 0), default, mobs.Get("base:zombie").Id));
        entities.Apply(new EntityHurt(id), 5);
        Assert.True(entities.TryGet(id, out var entity));
        Assert.Equal(1, MobPose.Flash(5 - entity.HurtAt));
        Assert.NotNull(entities.RaycastMob(mobs, new Vector3d(0, 1, 0), Vector3.UnitX, 3, 1));
        entities.Apply(new EntityDied(id), 6);
        Assert.Null(entities.RaycastMob(mobs, new Vector3d(0, 1, 0), Vector3.UnitX, 3, 1));
        entities.RemoveDead(6.5);
        Assert.True(entities.TryGet(id, out _));
        entities.RemoveDead(6.7);
        Assert.False(entities.TryGet(id, out _));
    }

    [Fact]
    public void DeathPose_FallsSideways()
    {
        var model = MobModel.Fallback(0.6, 1.8);
        var standing = new Matrix4x4[model.Parts.Length];
        var dead = new Matrix4x4[model.Parts.Length];
        MobPose.Compute(model, default, standing);
        MobPose.Compute(model, new MobPoseState(0, 0, 0, 0, 1), dead);
        var top = new Vector3(0, 1, 0);
        var up = Vector3.TransformNormal(top, standing[0]);
        var side = Vector3.TransformNormal(top, dead[0]);
        Assert.Equal(1, up.Y, 4);
        Assert.Equal(0, side.Y, 4);
        Assert.Equal(-1, side.X, 4);
    }
}

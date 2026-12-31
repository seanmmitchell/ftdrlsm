using System;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Serialization;
using BrilliantSkies.Core.ResourceAccess;
using BrilliantSkies.Effects;
using BrilliantSkies.Effects.Explosions;
using BrilliantSkies.Effects.SoundSystem;
using UnityEngine;

namespace FtdExplosionRealism.Game
{
    /// <summary>Receives every explosion the game wants to show, before its limiter drops any.</summary>
    internal sealed class ExplosionHook : IExplosionVisualiser
    {
        private const BindingFlags Statics = BindingFlags.Static | BindingFlags.NonPublic, Inner = BindingFlags.Instance | BindingFlags.NonPublic;
        private static readonly FieldInfo? Slot = typeof(ExplosionVisualiser).GetField("_instance", Statics);
        private static readonly FieldInfo? Limit = typeof(ExplosionVisualiser).GetField("_limit", Inner);
        private static readonly FieldInfo? Cache = typeof(ComponentLoader<ParticleSystem>).GetField("_cache", Inner);

        private readonly Func<float, Vector3, bool> show;
        private readonly ComponentLoader<ParticleSystem>[] blank;
        private IExplosionVisualiser? before; private object? proxy;
        /// <summary>False: everything goes to the game untouched.</summary>
        public bool Active;
        /// <summary>What went wrong while showing a blast. Active is then false.</summary>
        public Exception? Failure { get; private set; }

        public static bool Possible => Slot != null && Limit != null && Cache != null;

        /// <param name="show">take note of an explosion. False: the game shall show this one itself</param>
        /// <param name="nothing">inactive GameObject with a stopped ParticleSystem that draws nothing</param>
        public ExplosionHook(Func<float, Vector3, bool> show, GameObject nothing)
        {
            this.show = show;
            var loader = new ComponentLoader<ParticleSystem>("ftd-explosion-realism/nothing");
            Cache!.SetValue(loader, nothing);
            blank = new[] { loader };
        }

        public bool Installed => proxy != null && ReferenceEquals(ExplosionVisualiser.Instance, proxy);
        /// <summary>Another mod already had its own object there. Ours calls it, so it may show its explosions as well.</summary>
        public bool Foreign => before != null && before.GetType() != typeof(ExplosionVisualiser);

        /// <summary>May be called every frame. An object that another mod has put on top of ours calls us, so putting ours on top again would go round in circles.</summary>
        public void Install()
        {
            var now = ExplosionVisualiser.Instance;                // creates the game's own one if needed
            if (ReferenceEquals(now, proxy) || proxy != null && now.GetType() != typeof(ExplosionVisualiser)) return;
            before = now;
            if (proxy == null)
            {
                var type = BuildProxy();
                proxy = FormatterServices.GetUninitializedObject(type);   // skips the private base constructor
                type.GetField("Target")!.SetValue(proxy, this);
            }
            if (now is ExplosionVisualiser) Limit!.SetValue(proxy, Limit.GetValue(now)); // so that others who look for it find it
            Slot!.SetValue(null, proxy);
        }

        /// <summary>False if another mod sits on top of us. Active = false is then all we may do.</summary>
        public bool Remove()
        {
            Active = false;
            if (proxy == null) return true;
            if (!Installed) return ExplosionVisualiser.Instance.GetType() == typeof(ExplosionVisualiser); // already gone
            if (before is ExplosionVisualiser) Slot!.SetValue(null, before); else PutBack(before!);
            return true;
        }

        /// <summary>Another mod may have written an object that is no ExplosionVisualiser at all, which reflection refuses to put back.</summary>
        private static void PutBack(IExplosionVisualiser old)
        {
            var m = new DynamicMethod("PutBack", null, new[] { typeof(object) }, typeof(ExplosionVisualiser), true); var il = m.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Stsfld, Slot!); il.Emit(OpCodes.Ret); ((Action<object>)m.CreateDelegate(typeof(Action<object>)))(old);
        }

        void IExplosionVisualiser.MakeExplosion(float size, Vector3 position, IAudioClip sound, bool pushToClient)
        {
            if (before == null) return;
            if (!Active || !(size > 0f) || float.IsInfinity(size)) { before.MakeExplosion(size, position, sound, pushToClient); return; }
            bool ours; try { ours = show(size, position); } catch (Exception e) { Active = false; Failure = e; ours = false; }
            if (!ours) { before.MakeExplosion(size, position, sound, pushToClient); return; }
            // The game still does its limiting, sound and network message. Only its particles are swapped for nothing.
            var huge = R_MuzzleFlashExplosion.EXP_Huge; var large = R_MuzzleFlashExplosion.EXP_Large;
            var medium = R_MuzzleFlashExplosion.EXP_Medium; var small = R_MuzzleFlashExplosion.EXP_Small;
            try
            {
                R_MuzzleFlashExplosion.EXP_Huge = R_MuzzleFlashExplosion.EXP_Large = R_MuzzleFlashExplosion.EXP_Medium = R_MuzzleFlashExplosion.EXP_Small = blank;
                before.MakeExplosion(size, position, sound, pushToClient);
            }
            finally
            {
                R_MuzzleFlashExplosion.EXP_Huge = huge; R_MuzzleFlashExplosion.EXP_Large = large;
                R_MuzzleFlashExplosion.EXP_Medium = medium; R_MuzzleFlashExplosion.EXP_Small = small;
            }
        }

        // class ExplosionProxy : ExplosionVisualiser, IExplosionVisualiser { public IExplosionVisualiser Target; void IExplosionVisualiser.MakeExplosion(...) => Target.MakeExplosion(...); }
        private static Type BuildProxy()
        {
            Type face = typeof(IExplosionVisualiser);
            var call = face.GetMethod("MakeExplosion");
            var type = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("FtdExplosionRealism.Proxy"), AssemblyBuilderAccess.Run).DefineDynamicModule("FtdExplosionRealism.Proxy")
                .DefineType("FtdExplosionRealism.ExplosionProxy", TypeAttributes.Public | TypeAttributes.Sealed, typeof(ExplosionVisualiser), new[] { face });
            var target = type.DefineField("Target", face, FieldAttributes.Public);
            var make = type.DefineConstructor(MethodAttributes.Public, CallingConventions.Standard, Type.EmptyTypes).GetILGenerator(); // never run, but a type needs one
            make.Emit(OpCodes.Ldarg_0); make.Emit(OpCodes.Call, typeof(object).GetConstructor(Type.EmptyTypes)); make.Emit(OpCodes.Ret);
            var method = type.DefineMethod("FtdExplosionRealism.MakeExplosion", MethodAttributes.Private | MethodAttributes.Virtual | MethodAttributes.Final | MethodAttributes.HideBySig | MethodAttributes.NewSlot,
                typeof(void), Array.ConvertAll(call.GetParameters(), p => p.ParameterType));
            var il = method.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Ldfld, target); il.Emit(OpCodes.Ldarg_1); il.Emit(OpCodes.Ldarg_2); il.Emit(OpCodes.Ldarg_3); il.Emit(OpCodes.Ldarg_S, (byte)4);
            il.Emit(OpCodes.Callvirt, call); il.Emit(OpCodes.Ret);
            type.DefineMethodOverride(method, call);
            return type.CreateType();
        }
    }
}

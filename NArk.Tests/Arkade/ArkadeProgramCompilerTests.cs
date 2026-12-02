using NArk.Arkade.Crypto;
using NArk.Arkade.Program;
using NArk.Arkade.Program.Models;
using NArk.Arkade.Scripts;
using NBitcoin;
using NBitcoin.Secp256k1;

namespace NArk.Tests.Arkade;

[TestFixture]
public class ArkadeProgramCompilerTests
{
    [Test]
    public void PlainMultisig_CompilesToServerCheckSig()
    {
        var (server, _, _) = GenerateThreeKeys();
        var program = new ArkadeProgram
        {
            Version = ArkadeProgram.SupportedVersion,
            Functions = new Dictionary<string, ArkadeFunction>
            {
                ["exit"] = new()
                {
                    Tapscript = new TapscriptSegment { Signers = [AsmToken.FromText("$server")] },
                },
            },
        };

        var compiled = ArkadeProgramCompiler.Compile(
            program, ServerArgs(server), new ArkadeProgramKeys { OperatorKey = server });

        Assert.That(compiled, Has.Count.EqualTo(1));
        var fn = compiled[0];
        Assert.That(fn.Name, Is.EqualTo("exit"));
        Assert.That(fn.ArkadeScriptBytes, Is.Null);

        var ops = ArkadeScript.Decode(fn.LeafScript);
        Assert.That(ops, Has.Count.EqualTo(2));
        Assert.That(ops[0].ToBytes(), Is.EqualTo(Op.GetPushOp(server.ToBytes()).ToBytes()));
        Assert.That(ops[1].Code, Is.EqualTo(OpcodeType.OP_CHECKSIG));
    }

    [Test]
    public void CsvSegment_PrependsSequenceGate()
    {
        var (server, _, _) = GenerateThreeKeys();
        var sequence = new Sequence(144);
        var program = new ArkadeProgram
        {
            Version = ArkadeProgram.SupportedVersion,
            Functions = new Dictionary<string, ArkadeFunction>
            {
                ["refund"] = new()
                {
                    Tapscript = new TapscriptSegment
                    {
                        Signers = [AsmToken.FromText("$server")],
                        Csv = sequence,
                    },
                },
            },
        };

        var compiled = ArkadeProgramCompiler.Compile(
            program, ServerArgs(server), new ArkadeProgramKeys { OperatorKey = server });

        var ops = ArkadeScript.Decode(compiled[0].LeafScript);
        Assert.That(ops[0].ToBytes(), Is.EqualTo(Op.GetPushOp(sequence.Value).ToBytes()));
        Assert.That(ops[1].Code, Is.EqualTo(OpcodeType.OP_CHECKSEQUENCEVERIFY));
        Assert.That(ops[2].Code, Is.EqualTo(OpcodeType.OP_DROP));
        Assert.That(ops[^1].Code, Is.EqualTo(OpcodeType.OP_CHECKSIG));
    }

    [Test]
    public void ScriptSegment_AppendsTweakedEmulatorKey()
    {
        var (server, _, emulator) = GenerateThreeKeys();
        var emulatorXOnly = ECXOnlyPubKey.Create(emulator.ToBytes());
        var program = new ArkadeProgram
        {
            Version = ArkadeProgram.SupportedVersion,
            Functions = new Dictionary<string, ArkadeFunction>
            {
                ["claim"] = new()
                {
                    Tapscript = new TapscriptSegment { Signers = [AsmToken.FromText("$server")] },
                    ScriptSegment = new ArkadeScriptSegment
                    {
                        Asm = [AsmToken.FromText("OP_TXID")],
                    },
                },
            },
        };

        var compiled = ArkadeProgramCompiler.Compile(
            program,
            ServerArgs(server),
            new ArkadeProgramKeys { OperatorKey = server, EmulatorKey = emulatorXOnly });

        var fn = compiled[0];
        Assert.That(fn.ArkadeScriptBytes, Is.Not.Null);

        var expectedTweak = ArkadeTweak.Tweak(emulator, fn.ArkadeScriptBytes!);
        var ops = ArkadeScript.Decode(fn.LeafScript);

        // <server> CHECKSIGVERIFY <tweaked-emulator> CHECKSIG
        Assert.That(ops[0].ToBytes(), Is.EqualTo(Op.GetPushOp(server.ToBytes()).ToBytes()));
        Assert.That(ops[1].Code, Is.EqualTo(OpcodeType.OP_CHECKSIGVERIFY));
        Assert.That(ops[2].ToBytes(), Is.EqualTo(Op.GetPushOp(expectedTweak.ToBytes()).ToBytes()));
        Assert.That(ops[3].Code, Is.EqualTo(OpcodeType.OP_CHECKSIG));
    }

    [Test]
    public void ScriptSegment_ToScriptBuilder_IsArkadeBound()
    {
        var (server, _, emulator) = GenerateThreeKeys();
        var emulatorXOnly = ECXOnlyPubKey.Create(emulator.ToBytes());
        var program = new ArkadeProgram
        {
            Version = ArkadeProgram.SupportedVersion,
            Functions = new Dictionary<string, ArkadeFunction>
            {
                ["claim"] = new()
                {
                    Tapscript = new TapscriptSegment { Signers = [AsmToken.FromText("$server")] },
                    ScriptSegment = new ArkadeScriptSegment { Asm = [AsmToken.FromText("OP_TXID")] },
                },
            },
        };

        var compiled = ArkadeProgramCompiler.Compile(
            program,
            ServerArgs(server),
            new ArkadeProgramKeys { OperatorKey = server, EmulatorKey = emulatorXOnly });

        var builder = compiled[0].ToScriptBuilder();

        Assert.That(builder, Is.InstanceOf<IArkadeBoundScriptBuilder>());
        var arkadeBound = (IArkadeBoundScriptBuilder)builder;
        Assert.That(arkadeBound.ArkadeScript, Is.EqualTo(compiled[0].ArkadeScriptBytes));
        Assert.That(arkadeBound.EmulatorKeys, Has.Count.EqualTo(1));
        Assert.That(arkadeBound.EmulatorKeys[0].ToBytes(), Is.EqualTo(emulator.ToBytes()));
        Assert.That(builder.BuildScript().Select(o => o.ToBytes()),
            Is.EqualTo(ArkadeScript.Decode(compiled[0].LeafScript).Select(o => o.ToBytes())));
    }

    [Test]
    public void PlainSegment_ToScriptBuilder_IsNotArkadeBound()
    {
        var (server, _, _) = GenerateThreeKeys();
        var program = new ArkadeProgram
        {
            Version = ArkadeProgram.SupportedVersion,
            Functions = new Dictionary<string, ArkadeFunction>
            {
                ["exit"] = new()
                {
                    Tapscript = new TapscriptSegment { Signers = [AsmToken.FromText("$server")] },
                },
            },
        };

        var compiled = ArkadeProgramCompiler.Compile(
            program, ServerArgs(server), new ArkadeProgramKeys { OperatorKey = server });

        var builder = compiled[0].ToScriptBuilder();
        Assert.That(builder, Is.Not.InstanceOf<IArkadeBoundScriptBuilder>());
    }

    [Test]
    public void ScriptSegment_WithoutEmulatorKey_Throws()
    {
        var (server, _, _) = GenerateThreeKeys();
        var program = new ArkadeProgram
        {
            Version = ArkadeProgram.SupportedVersion,
            Functions = new Dictionary<string, ArkadeFunction>
            {
                ["claim"] = new()
                {
                    Tapscript = new TapscriptSegment { Signers = [AsmToken.FromText("$server")] },
                    ScriptSegment = new ArkadeScriptSegment { Asm = [AsmToken.FromText("OP_TXID")] },
                },
            },
        };

        Assert.Throws<InvalidOperationException>(() => ArkadeProgramCompiler.Compile(
            program, new Dictionary<string, AsmToken>(), new ArkadeProgramKeys { OperatorKey = server }));
    }

    [Test]
    public void ParamSubstitution_ResolvesHashInCondition()
    {
        var (server, _, _) = GenerateThreeKeys();
        var hash = Convert.FromHexString("4d487dd3753a89bc9fe98401d1196523058251fc");
        var program = new ArkadeProgram
        {
            Version = ArkadeProgram.SupportedVersion,
            Functions = new Dictionary<string, ArkadeFunction>
            {
                ["claim"] = new()
                {
                    Tapscript = new TapscriptSegment
                    {
                        Signers = [AsmToken.FromText("$server")],
                        Asm =
                        [
                            AsmToken.FromText("HASH160"),
                            AsmToken.FromText("$hash"),
                            AsmToken.FromText("EQUALVERIFY"),
                        ],
                    },
                },
            },
        };

        var compiled = ArkadeProgramCompiler.Compile(
            program,
            ServerArgs(server, ("hash", AsmToken.FromBytes(hash))),
            new ArkadeProgramKeys { OperatorKey = server });

        var ops = ArkadeScript.Decode(compiled[0].LeafScript);
        Assert.That(ops[0].Code, Is.EqualTo(OpcodeType.OP_HASH160));
        Assert.That(ops[1].PushData, Is.EqualTo(hash));
        Assert.That(ops[2].Code, Is.EqualTo(OpcodeType.OP_EQUALVERIFY));
        Assert.That(ops[3].Code, Is.EqualTo(OpcodeType.OP_VERIFY));
    }

    [Test]
    public void ArkadeOpcodeInTapscriptAsm_Throws()
    {
        var (server, _, _) = GenerateThreeKeys();
        var program = new ArkadeProgram
        {
            Version = ArkadeProgram.SupportedVersion,
            Functions = new Dictionary<string, ArkadeFunction>
            {
                ["claim"] = new()
                {
                    Tapscript = new TapscriptSegment
                    {
                        Signers = [AsmToken.FromText("$server")],
                        Asm = [AsmToken.FromText("OP_TXID")],
                    },
                },
            },
        };

        Assert.Throws<InvalidOperationException>(() => ArkadeProgramCompiler.Compile(
            program, new Dictionary<string, AsmToken>(), new ArkadeProgramKeys { OperatorKey = server }));
    }

    /// <summary>
    /// A condition combined with a CSV delay is a legal leaf (the ts-sdk's
    /// <c>ConditionCSVMultisigTapscript</c>) — a hashlocked path that also waits out a relative
    /// delay, as the Lightning swap script's unilateral-claim leaf does.
    /// </summary>
    [Test]
    public void AsmAndCsvTogether_GateTheConditionThenTheDelay()
    {
        var (server, _, _) = GenerateThreeKeys();
        var program = new ArkadeProgram
        {
            Version = ArkadeProgram.SupportedVersion,
            Functions = new Dictionary<string, ArkadeFunction>
            {
                ["claim"] = new()
                {
                    Tapscript = new TapscriptSegment
                    {
                        Signers = [AsmToken.FromText("$server")],
                        Asm = [AsmToken.FromText("OP_1")],
                        Csv = new Sequence(1),
                    },
                },
            },
        };

        var compiled = ArkadeProgramCompiler.Compile(
            program, ServerArgs(server), new ArkadeProgramKeys { OperatorKey = server });

        // <condition> VERIFY <delay> CSV DROP <server> CHECKSIG — the order is consensus-visible.
        var ops = ArkadeScript.Decode(compiled[0].LeafScript);
        Assert.That(ops[0].Code, Is.EqualTo(OpcodeType.OP_1));
        Assert.That(ops[1].Code, Is.EqualTo(OpcodeType.OP_VERIFY));
        Assert.That(ops[2].ToBytes(), Is.EqualTo(Op.GetPushOp(new Sequence(1).Value).ToBytes()));
        Assert.That(ops[3].Code, Is.EqualTo(OpcodeType.OP_CHECKSEQUENCEVERIFY));
        Assert.That(ops[4].Code, Is.EqualTo(OpcodeType.OP_DROP));
        Assert.That(ops[5].ToBytes(), Is.EqualTo(Op.GetPushOp(server.ToBytes()).ToBytes()));
        Assert.That(ops[6].Code, Is.EqualTo(OpcodeType.OP_CHECKSIG));
    }

    [Test]
    public void CltvWithAnyOtherForm_Throws()
    {
        var (server, _, _) = GenerateThreeKeys();

        ArkadeProgram WithTapscript(TapscriptSegment tapscript) => new()
        {
            Version = ArkadeProgram.SupportedVersion,
            Functions = new Dictionary<string, ArkadeFunction> { ["refund"] = new() { Tapscript = tapscript } },
        };

        var withAsm = WithTapscript(new TapscriptSegment
        {
            Signers = [AsmToken.FromText("$server")],
            Asm = [AsmToken.FromText("OP_1")],
            Cltv = new LockTime(500_000_001),
        });
        var withCsv = WithTapscript(new TapscriptSegment
        {
            Signers = [AsmToken.FromText("$server")],
            Csv = new Sequence(1),
            Cltv = new LockTime(500_000_001),
        });

        Assert.Throws<InvalidOperationException>(() => ArkadeProgramCompiler.Compile(
            withAsm, ServerArgs(server), new ArkadeProgramKeys { OperatorKey = server }));
        Assert.Throws<InvalidOperationException>(() => ArkadeProgramCompiler.Compile(
            withCsv, ServerArgs(server), new ArkadeProgramKeys { OperatorKey = server }));
    }

    /// <summary>Args map pre-bound with the conventional <c>$server</c> param (plus any extras).</summary>
    private static Dictionary<string, AsmToken> ServerArgs(
        ECXOnlyPubKey server, params (string Name, AsmToken Value)[] extra)
    {
        var args = new Dictionary<string, AsmToken> { ["server"] = AsmToken.FromBytes(server.ToBytes()) };
        foreach (var (name, value) in extra) args[name] = value;
        return args;
    }

    private static (ECXOnlyPubKey server, ECXOnlyPubKey user, TaprootPubKey emulator) GenerateThreeKeys()
    {
        var rng = new Random(42);
        ECXOnlyPubKey Make()
        {
            var seed = new byte[32];
            rng.NextBytes(seed);
            var bytes = new Key(seed).PubKey.TaprootInternalKey.ToBytes();
            return ECXOnlyPubKey.Create(bytes);
        }
        var emulatorSeed = new byte[32];
        rng.NextBytes(emulatorSeed);
        var emulator = new Key(emulatorSeed).PubKey.GetTaprootFullPubKey().OutputKey;
        return (Make(), Make(), emulator);
    }
}

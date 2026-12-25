using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Mono.Cecil;
using SailwindHeraldChat.Core;

namespace HeraldClientSmoke
{
    internal static class HeraldViewRenderSmoke
    {
        private static void Check(bool ok, string detail)
        {
            if (!ok) throw new Exception("Herald page mirror: " + detail);
        }

        internal static void Run()
        {
            Wire();
            VisibleFragments();
            CompiledWiring();
        }

        private static HeraldViewCommand Text(string text) => new HeraldViewCommand(HeraldViewRole.Text,
            new HeraldViewRect(20, 40, 440, 26), new HeraldViewRect(20, 40, 440, 26), 0xff116633, 0, 21, 0, 0, text);
        private static HeraldViewCommand Flat() => new HeraldViewCommand(HeraldViewRole.Flat,
            new HeraldViewRect(0, -20, 80, 60), new HeraldViewRect(0, 0, 80, 40), 0xb0223344);

        private static void Wire()
        {
            var commands = new[] { Flat(), Text("World: Привет / 日本語 / 😀 e\u0301"), Text("<b>literal draft</b>") };
            Check(HeraldViewDisplayList.TryEncode(commands, out byte[] payload) &&
                HeraldViewDisplayList.TryEncode(commands, out byte[] second) && payload.SequenceEqual(second),
                "deterministic display bytes");
            Check(HeraldViewDisplayList.TryDecode(payload, out var list) && list.Count == 3 &&
                list[0].Role == HeraldViewRole.Flat && list[0].Rect.Y == -20 && list[0].Clip.Y == 0 &&
                list[1].Text == commands[1].Text && list[2].Text == commands[2].Text,
                "strict Unicode round trip and clipped source coordinates");
            bool Reject(byte[] b) => !HeraldViewDisplayList.TryDecode(b, out var invalid) && invalid == null;
            byte[] damaged = (byte[])payload.Clone(); damaged[0] = 2;
            Check(Reject(damaged) && Reject(payload.Take(payload.Length - 1).ToArray()) &&
                Reject(payload.Concat(new byte[]{0}).ToArray()), "wrong schema, truncation and trailing bytes are rejected");
            damaged = (byte[])payload.Clone(); damaged[3] = 255;
            Check(Reject(damaged), "unknown role cannot choose arbitrary resource");
            damaged = (byte[])payload.Clone(); damaged[4] = 255; damaged[5] = 127;
            Check(Reject(damaged), "malicious signed source rectangle");
            Check(HeraldViewDisplayList.TryEncode(new[]{Text("x")},out byte[] literal), "one valid text command");
            literal[30] = 255;
            Check(Reject(literal), "invalid UTF8");
            Check(!HeraldViewDisplayList.TryEncode(new[]{Text("\ud800")},out _) &&
                !HeraldViewDisplayList.TryEncode(new[]{Text("x\0y")},out _) &&
                !HeraldViewDisplayList.TryEncode(new[]{Text(new string('a',1025))},out _),
                "invalid UTF16, invisible controls and oversized string rejected");
            var overflowRect = new HeraldViewRect(1,1,int.MaxValue,int.MaxValue);
            Check(!HeraldViewDisplayList.TryEncode(new[]{new HeraldViewCommand(HeraldViewRole.Flat,
                    new HeraldViewRect(0,0,860,860),overflowRect,0xffffffff)},out _) &&
                !HeraldViewDisplayList.TryEncode(new[]{new HeraldViewCommand(HeraldViewRole.Pill,
                    new HeraldViewRect(0,0,40,40),new HeraldViewRect(0,0,40,40),0xffffffff,0,0,0,0,"hidden")},out _),
                "overflowing clip and hidden strings on sprites rejected");
            // If every real label's generator/source map is ambiguous, only
            // parchment decorations remain. Such a frame must invalidate the
            // mirror and leave the native branded fallback, not an empty leaf.
            Check(!HeraldViewDisplayList.TryEncode(new[]{Flat()},out _) &&
                !HeraldViewDisplayList.TryEncode(new[]{Flat(),Text("  \u200b\u200d ")},out _),
                "all failed labels/structural-only or invisible text cannot produce a mirror");
            Check(HeraldViewDisplayList.TryEncode(new[]{Flat(),Text("Herald")},out byte[] decorated),
                "at least one visible meaningful label permits a page");
            byte[] ornamentsOnly=decorated.Take(3+27).ToArray();
            ornamentsOnly[1]=1; ornamentsOnly[2]=0;
            Check(Reject(ornamentsOnly), "receiver rejects structural-only pages, even if a peer bypasses capture");
            Check(HeraldViewDisplayList.TryEncode(new[]{Text("Herald")}.Concat(Enumerable.Repeat(Flat(),127)).ToArray(),out byte[] bounded) &&
                HeraldViewDisplayList.TryDecode(bounded,out var max) && max.Count == 128 &&
                !HeraldViewDisplayList.TryEncode(new[]{Text("Herald")}.Concat(Enumerable.Repeat(Flat(),128)).ToArray(),out _) &&
                !HeraldViewDisplayList.TryEncode(Enumerable.Repeat(Text(new string('x',1000)),13).ToArray(),out _) &&
                Reject(new byte[HeraldViewDisplayList.MaxPayload+1]), "128 commands and 12 KiB total enforced in both directions");
            Console.WriteLine("  [PASS] bounded deterministic display-list bytes, strict UTF8, roles, geometry and cap");
        }

        private enum GeneratorStatus { None = 0, Failed = 4 }
        private sealed class GeneratorFixture
        {
            private GeneratorStatus m_LastValid = GeneratorStatus.Failed;
            public GeneratorStatus Status => m_LastValid;
        }

        private static void VisibleFragments()
        {
            var elements = new List<HeraldViewTextElement>();
            var runs = new List<HeraldViewTextRun>();
            var glyphs = new List<HeraldViewGlyph>();
            var clip = new HeraldViewRect(0,0,300,40);
            string source = "UNSEEN\nDRAFT 日本語 e\u0301 😀\nBOTTOM";
            Check(HeraldViewTextFragments.TryMap(source,source.Length,elements),"complete generated UTF16 map");
            int line = 0, x = 0;
            foreach(char ch in source)
            {
                if(ch=='\n') {glyphs.Add(new HeraldViewGlyph(line,default(HeraldViewRect)));line++;x=0;continue;}
                int y = line == 0 ? -30 : line==1 ? 10 : 50;
                glyphs.Add(new HeraldViewGlyph(line,char.IsWhiteSpace(ch)?default(HeraldViewRect):new HeraldViewRect(x,y,6,12)));
                x+=7;
            }
            Check(HeraldViewTextFragments.TrySelectRuns(source,elements,glyphs,clip,default(HeraldViewRect),runs),
                "visible source selection");
            string exported = string.Concat(runs.Select(r=>source.Substring(r.SourceStart,r.SourceLength)));
            Check(exported=="DRAFT 日本語 e\u0301 😀" && !exported.Contains("UNSEEN") && !exported.Contains("BOTTOM"),
                "only actual visible line includes committed or displayed IME text, not hidden draft/history");
            Check(!HeraldViewTextFragments.TryMap(source,source.Length-3,elements) && elements.Count==0,
                "ambiguous truncated source map must not expose any hidden substring");
            Check(HeraldViewTextFragments.SameSource("OLD DRAFT","OLD DRAFT") &&
                !HeraldViewTextFragments.SameSource("OLD DRAFT","NEW DRAFT") &&
                !HeraldViewTextFragments.SameSource("OLD DRAFT",null),
                "equal-length post-render text mutation cannot reuse previous glyph source");
            Check(HeraldViewTextFragments.HasGeneratedSource("draft","draft",true) &&
                !HeraldViewTextFragments.HasGeneratedSource("draft","draft",false) &&
                !HeraldViewTextFragments.HasGeneratedSource("draft","other",true),
                "native generation failure rejects even an exact cached string/settings");
            var enumReader = HarmonyLib.AccessTools.FieldRefAccess<GeneratorFixture,int>("m_LastValid");
            var fixture = new GeneratorFixture();
            Check(enumReader(fixture) == (int)fixture.Status && enumReader(fixture) != 0,
                "installed Harmony supports unboxed internal enum's verified int backing");
            source = "X😀e\u0301Z";
            Check(HeraldViewTextFragments.TryMap(source,source.Length,elements) && elements.Count == 4 &&
                elements[1].SourceLength==2 && elements[2].SourceLength==2,"surrogates and combining marks indivisible");
            glyphs.Clear();
            for(int i=0;i<source.Length;i++) glyphs.Add(new HeraldViewGlyph(0,new HeraldViewRect(i*10,8,7,10)));
            // Clip the second code unit of the emoji; entire cluster omitted.
            var occluder = new HeraldViewRect(20,8,7,10);
            Check(HeraldViewTextFragments.TrySelectRuns(source,elements,glyphs,clip,occluder,runs) &&
                string.Concat(runs.Select(r=>source.Substring(r.SourceStart,r.SourceLength)))=="Xe\u0301Z",
                "a partially clipped or occluded grapheme must never be split/transmitted");
            Check(HeraldViewTextFragments.TryMap(source,source.Length-1,elements) &&
                elements[1].GlyphLength==1 && elements[1].SourceLength==2, "scalar mapping also preserves surrogate pairs");
            Check(HeraldViewTextFragments.TryMap("👩\u200d⚓",4,elements) && elements.Count==1,
                "IME emoji joiner sequences cannot leak partial code units");
            Check(!HeraldViewTextFragments.TryMap("\udc00",1,elements),"invalid low surrogate rejected");
            Check(!HeraldViewTextFragments.Visible(new HeraldViewRect(5,-1,8,20),clip,default(HeraldViewRect)) &&
                !HeraldViewTextFragments.Visible(new HeraldViewRect(5,5,8,20),clip,new HeraldViewRect(10,8,30,30)),
                "partial viewport and floating opaque pill clip fences");
            Console.WriteLine("  [PASS] viewport-only fragments, hidden history, visible draft/IME, Unicode graphemes and occlusion");
        }

        private static void CompiledWiring()
        {
            using var asm = AssemblyDefinition.ReadAssembly(typeof(HeraldViewDisplayList).Assembly.Location);
            var ui = asm.MainModule.GetType("SailwindHeraldChat.Client.HeraldParchmentUi");
            var passive = asm.MainModule.GetType("SailwindHeraldChat.Client.HeraldMirroredPageTexture");
            Check(ui != null && passive != null,"actual renderer/capture classes missing");
            MethodDefinition Method(TypeDefinition t,string name)=>t.Methods.Single(m=>m.Name==name);
            bool Calls(MethodDefinition m,string name)=>m.HasBody&&m.Body.Instructions.Any(i=>i.Operand is MethodReference c&&c.Name==name);
            var render=Method(ui,"RenderPage").Body.Instructions.ToList();
            int actual=render.FindIndex(i=>i.Operand is MethodReference c&&c.Name=="Render");
            int prepare=render.FindIndex(i=>i.Operand is MethodReference c&&c.Name=="PrepareMirrorRender");
            int complete=render.FindIndex(i=>i.Operand is MethodReference c&&c.Name=="CompleteMirrorRender");
            Check(actual>=0&&prepare>=0&&prepare<actual&&complete>actual&&Calls(Method(ui,"RenderPage"),"InvalidateMirrorRender")&&
                Calls(Method(ui,"Hide"),"ClearMirrorCapture")&&
                Calls(Method(ui,"SetMirrorDisclosure"),"ClearMirrorCapture")&&Calls(Method(ui,"SetMirrorDisclosure"),"ApplyMirrorFooter"),
                "prepare before render, publish only after; exceptions, hide and lease loss invalidate private bytes");
            Check(Calls(Method(ui,"PrepareMirrorRender"),"MirrorWitnessesMatch")&&
                Calls(Method(ui,"CompleteMirrorRender"),"MirrorWitnessesMatch")&&
                Calls(Method(ui,"CompleteMirrorRender"),"InvalidateMirrorRender")&&
                Calls(Method(ui,"MirrorWitnessesMatch"),"SameSource")&&
                Calls(Method(ui,"MirrorWitnessesMatch"),"GeneratorSucceeded")&&
                Calls(Method(ui,"GeneratorMatchesSource"),"GeneratorSucceeded")&&
                Calls(Method(ui,"MirrorWitnessesMatch"),"HasGeneratedSource")&&Calls(Method(ui,"GeneratorMatchesSource"),"HasGeneratedSource")&&
                Method(ui,".cctor").Body.Instructions.Any(i=>Equals(i.Operand,"m_LastValid"))&&
                Calls(Method(ui,"CaptureMirrorText"),"GeneratorMatchesSource")&&
                Method(ui,"CaptureMirrorText").Body.Instructions.Any(i=>i.Operand is FieldReference f&&f.Name=="_mirrorDisclosureVisible")&&
                Method(ui,"PrepareMirrorRender").Body.Instructions.Any(i=>i.Operand is FieldReference f&&f.Name=="_mirrorDisclosureVisible"),
                "native generated string/source witness rejects same-size callback substitution and requires visible disclosure run");
            Check(Calls(Method(ui,"CaptureMirrorTree"),"get_activeInHierarchy")&&Calls(Method(ui,"CaptureMirrorTree"),"get_cull")&&
                Calls(Method(ui,"CaptureMirrorTree"),"Intersect")&&Calls(Method(ui,"CaptureMirrorTree"),"CaptureMirrorText")&&
                Calls(Method(ui,"CaptureMirrorText"),"get_cachedTextGenerator")&&Calls(Method(ui,"CaptureMirrorText"),"TrySelectRuns")&&
                !Calls(Method(ui,"CaptureMirrorText"),"get_CurrentDraft"),
                "actual visible graphic tree, active tab, mask and generated text, not private model or raw input");
            var captureMethods=ui.Methods.Where(m=>m.Name.StartsWith("CaptureMirror")||m.Name=="EmitMirrorRun").ToArray();
            Check(!captureMethods.SelectMany(m=>m.Body.Instructions).Any(i=>i.Operand is MethodReference c&&
                (c.DeclaringType.Name=="HeraldChatModel"||c.DeclaringType.Name=="HeraldInputField"||
                 c.DeclaringType.Name=="ChatEntryDto"||c.Name=="ReadPixels"))&&
                !Method(ui,"TryCaptureVisiblePage").Body.Instructions.Any(i=>i.Operand is MethodReference c&&
                    (c.Name=="TryEncode"||c.Name=="CaptureMirrorTree"||c.Name=="Render")),
                "no hidden model/draft access, texture readback or per-poll capture allocations");
            Check(Calls(Method(ui,"TryCaptureVisiblePage"),"get_PageTexture") &&
                Calls(Method(ui,"TryCaptureVisiblePage"),"InvalidateMirrorRender") &&
                Calls(Method(ui,"get_PageTexture"),"IsCreated"),
                "a lost native backing texture invalidates cached mirror bytes before any publisher poll");
            var calls=passive.Methods.Where(m=>m.HasBody).SelectMany(m=>m.Body.Instructions)
                .Select(i=>i.Operand).OfType<MethodReference>().ToArray();
            Check(calls.Any(c=>c.Name=="Render")&&calls.Any(c=>c.Name=="MirrorSprite")&&calls.Any(c=>c.Name=="MirrorFont")&&
                calls.Any(c=>c.Name=="set_supportRichText")&&calls.Any(c=>c.Name=="set_raycastTarget")&&
                calls.Where(c=>c.Name=="AddComponent").OfType<GenericInstanceMethod>()
                    .All(c=>new[]{"Canvas","Camera","RectMask2D","Text","Image"}.Contains(c.GenericArguments[0].Name))&&
                !calls.Any(c=>c.Name=="SendPacket"||c.DeclaringType.Name=="HeraldInputField"||c.DeclaringType.Name=="EventSystem"),
                "passive baker only whitelisted visual components, no controls or transport");
            Check(Calls(Method(passive,"EnsureBuilt"),"ReleaseBuildResources")&&
                Calls(Method(passive,"EnsureRendered"),"ReleaseBuildResources")&&
                Calls(Method(passive,"Dispose"),"ReleaseBuildResources")&&
                Method(passive,"EnsureBuilt").Body.Instructions.Any(i=>i.Operand is FieldReference f&&f.Name=="_page")&&
                Method(passive,"EnsureRendered").Body.Instructions.Any(i=>i.Operand is FieldReference f&&f.Name=="_nextBuildAt")&&
                Calls(Method(passive,"ReleaseBuildResources"),"Destroy")&&Calls(Method(passive,"ReleaseBuildResources"),"Release"),
                "failed partial build / retry / disposal release tracked roots, texture and page, with bounded retry");
            Console.WriteLine("  [PASS] exact render/source/disclosure/cache wiring, active viewport capture and passive noninteractive baker");
        }
    }
}

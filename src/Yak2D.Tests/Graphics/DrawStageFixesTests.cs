using System;
using System.Linq;
using System.Numerics;
using System.Reflection;
using NSubstitute;
using Xunit;
using Yak2D.Graphics;
using Yak2D.Internal;

namespace Yak2D.Tests
{
    public class DrawStageFixesTests
    {
        private static RenderStageVisitor RealVisitor() =>
            new RenderStageVisitor(null, null, null, null, null, null, null, null, null, null, null, null, null, null);

        private static int CallCount(object substitute, string methodName) =>
            substitute.ReceivedCalls().Count(c => c.GetMethodInfo().Name == methodName);

        private static IDrawStageModel DrawModelThatCachesItself()
        {
            var model = Substitute.For<IDrawStageModel>();
            model.When(x => x.CacheInstanceInVisitor(Arg.Any<IRenderStageVisitor>()))
                 .Do(ci => ci.Arg<IRenderStageVisitor>().CacheStageModel(model));
            return model;
        }

        private static DrawRequest ColouredTriangle() => new DrawRequest
        {
            CoordinateSpace = CoordinateSpace.Screen,
            FillType = FillType.Coloured,
            Colour = Colour.White,
            Vertices = new Vertex2D[] { new Vertex2D(), new Vertex2D(), new Vertex2D() },
            Indices = new int[] { 0, 1, 2 },
            Depth = 0.5f,
            Layer = 0
        };

        // G1: Drawing.Draw's fast path trusts _cachedDrawStageKey, but CreatePersistentDrawQueue /
        // RemovePersistentDrawQueue / ClearDynamicDrawRequestQueue re-point the visitor cache at another
        // stage without updating the key. The next Draw to the original stage lands in the other stage.
        [Fact]
        public void G1_Draw_AfterClearingAnotherStage_DrawsIntoTheRightStage()
        {
            var manager = Substitute.For<IRenderStageManager>();
            var a = DrawModelThatCachesItself();
            var b = DrawModelThatCachesItself();
            manager.RetrieveStageModel(1UL).Returns(a);
            manager.RetrieveStageModel(2UL).Returns(b);

            var drawing = new Drawing(Substitute.For<IFrameworkMessenger>(), manager, RealVisitor(),
                                      Substitute.For<IFontManager>(), Substitute.For<IGpuSurfaceManager>());

            var r = ColouredTriangle();
            drawing.Draw(1UL, ref r);                 // stage A, caches A, key = A
            drawing.ClearDynamicDrawRequestQueue(2UL); // re-points visitor cache at B, key still A
            r = ColouredTriangle();
            drawing.Draw(1UL, ref r);                 // should go to A

            Assert.Equal(2, CallCount(a, nameof(IDrawStageModel.DrawToDynamicQueue)));
            Assert.Equal(0, CallCount(b, nameof(IDrawStageModel.DrawToDynamicQueue)));
        }

        // G3: DrawStageModel only re-batches when _stageIsSortedAndProcessed is false, and only dynamic adds
        // and ClearDynamicDrawQueue reset it. Adding (or removing) a persistent queue after the stage has been
        // processed leaves the old batches in place, so the new queue is not drawn (or a removed one still is)
        // until something else touches the dynamic queue. A stage with clearDynamicRequestQueueEachFrame=false
        // that only uses persistent queues never re-batches.
        [Fact]
        public void G3_AddPersistentQueue_AfterProcess_IsRebatched()
        {
            var batcher = Substitute.For<IDrawStageBatcher>();
            var queues = Substitute.For<IDrawQueueGroup>();
            queues.CreateNewPersistentQueue(Arg.Any<InternalDrawRequest[]>(), Arg.Any<bool>())
                  .Returns(new QueueWrap { Id = 5UL });

            var model = new DrawStageModel(batcher, queues, BlendState.Alpha);

            model.Process();
            model.AddPersistentQueue(new InternalDrawRequest[1]);
            model.Process();

            batcher.Received(2).Process(Arg.Any<QueueWrap>(), Arg.Any<System.Collections.Generic.List<QueueWrap>>());
        }

        [Fact]
        public void G3b_RemovePersistentQueue_AfterProcess_IsRebatched()
        {
            var batcher = Substitute.For<IDrawStageBatcher>();
            var queues = Substitute.For<IDrawQueueGroup>();

            var model = new DrawStageModel(batcher, queues, BlendState.Alpha);

            model.Process();
            model.RemovePersistentQueue(5UL);
            model.Process();

            batcher.Received(2).Process(Arg.Any<QueueWrap>(), Arg.Any<System.Collections.Generic.List<QueueWrap>>());
        }

        // G4: CreatePersistentDistortQueue reads requests[r].Texture0.Id with no null check (Coloured requests
        // normally leave the textures null; CreatePersistentDrawQueue handles that), so it throws
        // NullReferenceException instead of creating the queue.
        [Fact]
        public void G4_CreatePersistentDistortQueue_ColouredRequestWithNullTextures_DoesNotThrow()
        {
            var manager = Substitute.For<IRenderStageManager>();
            var distortion = Substitute.For<IDistortionStageModel>();
            distortion.When(x => x.CacheInstanceInVisitor(Arg.Any<IRenderStageVisitor>()))
                      .Do(ci => ci.Arg<IRenderStageVisitor>().CacheStageModel(distortion));
            distortion.AddPersistentQueue(Arg.Any<InternalDrawRequest[]>(), Arg.Any<bool>())
                      .Returns(new PersistentDrawQueueReference(9UL));
            manager.RetrieveStageModel(1UL).Returns(distortion);

            var drawing = new Drawing(Substitute.For<IFrameworkMessenger>(), manager, RealVisitor(),
                                      Substitute.For<IFontManager>(), Substitute.For<IGpuSurfaceManager>());

            var requests = new[]
            {
                new DistortionDrawRequest
                {
                    CoordinateSpace = CoordinateSpace.Screen,
                    FillType = FillType.Coloured,
                    Colour = Colour.White,
                    Vertices = new Vertex2D[] { new Vertex2D(), new Vertex2D(), new Vertex2D() },
                    Indices = new int[] { 0, 1, 2 }
                }
            };

            var ex = Record.Exception(() => drawing.CreatePersistentDistortQueue(1UL, requests));

            Assert.Null(ex);
        }

        // A5: IDrawing.Draw(..., validate) (IDrawing.cs:91, drawing.md:126) never reaches the queue:
        // Drawing.cs:334 calls DrawToDynamicQueue without the validate argument, so it is always false.
        [Fact]
        public void A5_Drawing_Draw_PassesValidateFlagToQueue()
        {
            var manager = Substitute.For<IRenderStageManager>();
            var visitor = Visitor();
            var model = DrawModel(manager, visitor, 7UL);
            var drawing = new Drawing(Substitute.For<IFrameworkMessenger>(), manager, visitor,
                                      Substitute.For<IFontManager>(), Substitute.For<IGpuSurfaceManager>());

            var request = Triangle();
            drawing.Draw(7UL, ref request, validate: true);

            var call = model.ReceivedCalls().Single(c => c.GetMethodInfo().Name == nameof(IDrawStageModel.DrawToDynamicQueue));
            Assert.True((bool)call.GetArguments()[11], "validate reached the queue as false");
        }

        // Shared rig: a Drawing / Stages over a real RenderStageVisitor and substitute stage models.
        private static RenderStageVisitor Visitor() =>
            new RenderStageVisitor(null, null, null, null, null, null, null, null, null, null, null, null, null, null);

        private static IDrawStageModel DrawModel(IRenderStageManager manager, IRenderStageVisitor visitor, ulong id)
        {
            var model = Substitute.For<IDrawStageModel>();
            model.When(m => m.CacheInstanceInVisitor(Arg.Any<IRenderStageVisitor>()))
                 .Do(c => c.Arg<IRenderStageVisitor>().CacheStageModel(model));
            manager.RetrieveStageModel(id).Returns(model);
            return model;
        }

        private static DrawRequest Triangle() => new DrawRequest
        {
            CoordinateSpace = CoordinateSpace.Screen,
            FillType = FillType.Coloured,
            Vertices = new Vertex2D[3],
            Indices = new[] { 0, 1, 2 },
            Colour = Colour.White,
            Depth = 0.5f,
            Layer = 0
        };

        // P5-04 (refutation attempt of P3 F32): CreatePersistentDrawQueue's dual-texture check compares ITexture
        // references (Drawing.cs:81); two wrappers of one id pass it. The dynamic path compares ids.
        [Fact]
        public void P5_04_PersistentDualTextured_SameTextureIdInTwoWrappers_IsRejected()
        {
            var manager = Substitute.For<IRenderStageManager>();
            var drawing = new Drawing(Substitute.For<IFrameworkMessenger>(), manager,
                                      new RenderStageVisitor(null, null, null, null, null, null, null, null, null, null, null, null, null, null),
                                      Substitute.For<IFontManager>(), Substitute.For<IGpuSurfaceManager>());
            var a = Substitute.For<ITexture>(); a.Id.Returns(7UL);
            var b = Substitute.For<ITexture>(); b.Id.Returns(7UL);
            var request = new DrawRequest
            {
                CoordinateSpace = CoordinateSpace.Screen,
                FillType = FillType.DualTextured,
                Vertices = new Vertex2D[] { new Vertex2D(), new Vertex2D(), new Vertex2D() },
                Indices = new int[] { 0, 1, 2 },
                Colour = Colour.White,
                Texture0 = a,
                Texture1 = b,
                TextureWrap0 = TextureCoordinateMode.Wrap,
                TextureWrap1 = TextureCoordinateMode.Wrap,
                Depth = 0.5f,
                Layer = 0
            };

            var ex = Record.Exception(() => drawing.CreatePersistentDrawQueue(1UL, new[] { request }));
            Assert.NotNull(ex);
            Assert.Contains("two unique textures", ex.Message);
        }

        private static Drawing NewDrawing(IRenderStageManager manager) =>
            new Drawing(Substitute.For<IFrameworkMessenger>(), manager, RealVisitor(),
                        Substitute.For<IFontManager>(), Substitute.For<IGpuSurfaceManager>());

        private static IDistortionStageModel DistortionModelThatCachesItself()
        {
            var model = Substitute.For<IDistortionStageModel>();
            model.When(x => x.CacheInstanceInVisitor(Arg.Any<IRenderStageVisitor>()))
                 .Do(ci => ci.Arg<IRenderStageVisitor>().CacheStageModel(model));
            model.AddPersistentQueue(Arg.Any<InternalDrawRequest[]>(), Arg.Any<bool>())
                 .Returns(new PersistentDrawQueueReference(9UL));
            return model;
        }

        private static ITexture Tex(ulong id)
        {
            var t = Substitute.For<ITexture>();
            t.Id.Returns(id);
            return t;
        }

        // Drawing.cs:320-329: Draw to an id that is not a draw stage caches that model in another visitor slot,
        // then draws into whatever draw stage the visitor last held. It must throw instead.
        [Fact]
        public void T01_Draw_ToAStageThatIsNotADrawStage_Throws()
        {
            var manager = Substitute.For<IRenderStageManager>();
            var a = DrawModelThatCachesItself();
            var colour = Substitute.For<IColourEffectsStageModel>();
            colour.When(x => x.CacheInstanceInVisitor(Arg.Any<IRenderStageVisitor>()))
                  .Do(ci => ci.Arg<IRenderStageVisitor>().CacheStageModel(colour));
            manager.RetrieveStageModel(1UL).Returns(a);
            manager.RetrieveStageModel(3UL).Returns(colour);
            var drawing = NewDrawing(manager);

            var r = ColouredTriangle();
            drawing.Draw(1UL, ref r);
            r = ColouredTriangle();

            Assert.Throws<Yak2DException>(() => drawing.Draw(3UL, ref r));
            Assert.Equal(1, CallCount(a, nameof(IDrawStageModel.DrawToDynamicQueue)));
        }

        // Drawing.cs:813: DrawDistortion drops the validate argument, like Draw at :334.
        [Fact]
        public void T01_DrawDistortion_PassesValidateFlagToQueue()
        {
            var manager = Substitute.For<IRenderStageManager>();
            var d = DistortionModelThatCachesItself();
            manager.RetrieveStageModel(4UL).Returns(d);
            var drawing = NewDrawing(manager);

            var request = new DistortionDrawRequest
            {
                CoordinateSpace = CoordinateSpace.Screen,
                FillType = FillType.Coloured,
                Colour = Colour.White,
                Vertices = new Vertex2D[3],
                Indices = new[] { 0, 1, 2 }
            };
            drawing.DrawDistortion(4UL, ref request, validate: true);

            var call = d.ReceivedCalls().Single(c => c.GetMethodInfo().Name == nameof(IDrawStageModel.DrawToDynamicQueue));
            Assert.True((bool)call.GetArguments()[11], "validate reached the distortion queue as false");
        }

        // N2: only Draw normalises wrap modes (Drawing.cs:265-290). A Textured request left at the default
        // TextureWrap0 = None in a persistent queue batches with Wrap requests on the same texture.
        [Fact]
        public void T01_CreatePersistentDrawQueue_NormalisesWrapModes()
        {
            var manager = Substitute.For<IRenderStageManager>();
            var a = DrawModelThatCachesItself();
            InternalDrawRequest[] seen = null;
            a.AddPersistentQueue(Arg.Do<InternalDrawRequest[]>(x => seen = x), Arg.Any<bool>())
             .Returns(new PersistentDrawQueueReference(2UL));
            manager.RetrieveStageModel(1UL).Returns(a);
            var drawing = NewDrawing(manager);

            var textured = ColouredTriangle();
            textured.FillType = FillType.Textured;
            textured.Texture0 = Tex(5UL);
            textured.TextureWrap0 = TextureCoordinateMode.None;
            textured.TextureWrap1 = TextureCoordinateMode.Mirror;
            var coloured = ColouredTriangle();
            coloured.TextureWrap0 = TextureCoordinateMode.Mirror;

            drawing.CreatePersistentDrawQueue(1UL, new[] { textured, coloured });

            Assert.Equal(TextureCoordinateMode.Wrap, seen[0].TextureMode0);
            Assert.Equal(TextureCoordinateMode.None, seen[0].TextureMode1);
            Assert.Equal(TextureCoordinateMode.None, seen[1].TextureMode0);
        }

        [Fact]
        public void T01_DrawDistortion_NormalisesWrapModes()
        {
            var manager = Substitute.For<IRenderStageManager>();
            var d = DistortionModelThatCachesItself();
            manager.RetrieveStageModel(4UL).Returns(d);
            var drawing = NewDrawing(manager);

            var request = new DistortionDrawRequest
            {
                CoordinateSpace = CoordinateSpace.Screen,
                FillType = FillType.Textured,
                Texture0 = Tex(5UL),
                TextureWrap0 = TextureCoordinateMode.None,
                Colour = Colour.White,
                Vertices = new Vertex2D[3],
                Indices = new[] { 0, 1, 2 }
            };
            drawing.DrawDistortion(4UL, ref request);

            var call = d.ReceivedCalls().Single(c => c.GetMethodInfo().Name == nameof(IDrawStageModel.DrawToDynamicQueue));
            Assert.Equal(TextureCoordinateMode.Wrap, (TextureCoordinateMode)call.GetArguments()[7]);
        }

        [Fact]
        public void T01_CreatePersistentDistortQueue_NormalisesWrapModes()
        {
            var manager = Substitute.For<IRenderStageManager>();
            var d = DistortionModelThatCachesItself();
            InternalDrawRequest[] seen = null;
            d.AddPersistentQueue(Arg.Do<InternalDrawRequest[]>(x => seen = x), Arg.Any<bool>())
             .Returns(new PersistentDrawQueueReference(9UL));
            manager.RetrieveStageModel(4UL).Returns(d);
            var drawing = NewDrawing(manager);

            var requests = new[]
            {
                new DistortionDrawRequest
                {
                    CoordinateSpace = CoordinateSpace.Screen,
                    FillType = FillType.Textured,
                    Texture0 = Tex(5UL),
                    TextureWrap0 = TextureCoordinateMode.None,
                    Colour = Colour.White,
                    Vertices = new Vertex2D[3],
                    Indices = new[] { 0, 1, 2 }
                }
            };
            drawing.CreatePersistentDistortQueue(4UL, requests);

            Assert.Equal(TextureCoordinateMode.Wrap, seen[0].TextureMode0);
        }

        // Drawing.cs:613: a null tag from AddPersistentQueue is dereferenced (NullReferenceException).
        [Fact]
        public void T01_CreatePersistentDistortQueue_NullTagFromStage_ThrowsYak2DException()
        {
            var manager = Substitute.For<IRenderStageManager>();
            var d = Substitute.For<IDistortionStageModel>();
            d.When(x => x.CacheInstanceInVisitor(Arg.Any<IRenderStageVisitor>()))
             .Do(ci => ci.Arg<IRenderStageVisitor>().CacheStageModel(d));
            d.AddPersistentQueue(Arg.Any<InternalDrawRequest[]>(), Arg.Any<bool>()).Returns((IPersistentDrawQueue)null);
            manager.RetrieveStageModel(4UL).Returns(d);
            var drawing = NewDrawing(manager);

            var requests = new[]
            {
                new DistortionDrawRequest
                {
                    CoordinateSpace = CoordinateSpace.Screen,
                    FillType = FillType.Coloured,
                    Colour = Colour.White,
                    Vertices = new Vertex2D[3],
                    Indices = new[] { 0, 1, 2 }
                }
            };

            Assert.Throws<Yak2DException>(() => drawing.CreatePersistentDistortQueue(4UL, requests));
        }

        // N8: DrawQueue.AddIfValid (DrawQueue.cs:119-211) never checks that indices are inside the request's
        // own vertices, so index 3 of a 3-vertex request reads the next request's vertex in the shared buffer.
        [Fact]
        public void T01_DrawQueue_AddIfValid_RejectsIndexOutsideVertices()
        {
            var queue = new DrawQueue(Substitute.For<IFrameworkMessenger>(), 12, 4, false);
            var space = CoordinateSpace.Screen;
            var type = FillType.Coloured;
            var colour = Colour.White;
            var vertices = new Vertex2D[3];
            var indices = new[] { 0, 1, 3 };
            var t0 = 0UL;
            var t1 = 0UL;
            var m0 = TextureCoordinateMode.None;
            var m1 = TextureCoordinateMode.None;
            var depth = 0.5f;
            var layer = 0;

            Assert.False(queue.AddIfValid(ref space, ref type, ref colour, ref vertices, ref indices,
                                          ref t0, ref t1, ref m0, ref m1, ref depth, ref layer));

            indices = new[] { 0, 1, -1 };
            Assert.False(queue.AddIfValid(ref space, ref type, ref colour, ref vertices, ref indices,
                                          ref t0, ref t1, ref m0, ref m1, ref depth, ref layer));
        }
    }
}

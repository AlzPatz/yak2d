namespace Yak2D.Internal
{
    //Shared disallowed-type lists for IGpuSurfaceManager.RetrieveSurface
    //A surface is rejected if its type carries every flag of any entry
    //Entries must stay specific (e.g. RenderTarget | Internal, not bare Internal),
    //as bare Internal would also catch the window (SwapChainOutput | Internal) and font textures (Texture | Internal)
    public static class DisallowedSurfaceTypes
    {
        //Texture inputs: the window has no texture / resource set to sample from,
        //and internal render targets are reserved for framework use
        public static readonly GpuSurfaceType[] Source = new GpuSurfaceType[] { GpuSurfaceType.SwapChainOutput, GpuSurfaceType.RenderTarget | GpuSurfaceType.Internal };

        //Render stage targets: textures (not render targets) have no framebuffer,
        //and internal render targets are reserved for framework use
        public static readonly GpuSurfaceType[] StageTarget = new GpuSurfaceType[] { GpuSurfaceType.Texture, GpuSurfaceType.RenderTarget | GpuSurfaceType.Internal };

        //Clear colour / depth targets: textures are fixed content with no framebuffer or depth,
        //and internal render targets are reserved for framework use
        public static readonly GpuSurfaceType[] ClearTarget = new GpuSurfaceType[] { GpuSurfaceType.Texture, GpuSurfaceType.RenderTarget | GpuSurfaceType.Internal };
    }
}

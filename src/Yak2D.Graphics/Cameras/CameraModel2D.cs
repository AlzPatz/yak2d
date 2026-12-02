using System.Numerics;
using NeoVeldrid;
using Yak2D.Internal;

namespace Yak2D.Graphics
{
    public class CameraModel2D : ICameraModel2D
    {
        public ResourceSet ResourceSet
        {
            get
            {
                UploadIfDirty();
                return _resourceSet;
            }
        }

        private readonly ISystemComponents _components;

        private DeviceBuffer _worldViewProjectionBuffer;
        private ResourceLayout _resourceLayout;
        private ResourceSet _resourceSet;

        private Matrix4x4 _worldMatrix;
        private Matrix4x4 _screenMatrix;
        private bool _buffersDirty;

        private float _zoom;
        private Vector2 _worldCameraFocus;
        private float _worldCameraRotationRads; //Positive is Clockwise from Positive UnitY
        private uint _virtualResolutionX;
        private uint _virtualResolutionY;

        public CameraModel2D(ISystemComponents components,
                                uint initVirtualResolutionX,
                                uint initVirtualResolutionY,
                                float initialZoom,
                                Vector2 initialWorldFocusPosition)
        {
            ValidateResolution(initVirtualResolutionX, initVirtualResolutionY);

            _components = components;

            _worldViewProjectionBuffer = components.Factory.CreateBuffer(new BufferDescription(128, BufferUsage.UniformBuffer | BufferUsage.Dynamic));

            _resourceLayout = components.Factory.CreateResourceLayout(
                new ResourceLayoutDescription(
                    new ResourceLayoutElementDescription("WorldViewProjection", ResourceKind.UniformBuffer, ShaderStages.Vertex)
                )
            );

            _resourceSet = components.Factory.CreateResourceSet(
                    new ResourceSetDescription(_resourceLayout, _worldViewProjectionBuffer)
            );

            _zoom = 1.0f;

            SetWorldFocusAndZoom(initialWorldFocusPosition, initialZoom);
            SetWorldRotationRadiansClockwiseFromPositiveY(0.0f);
            SetResolution(initVirtualResolutionX, initVirtualResolutionY);

            UpdateScreenMatrix();
            UpdateWorldMatrix();
        }

        public void Destroy()
        {
            _resourceSet.Dispose();
            _resourceLayout.Dispose();
            _worldViewProjectionBuffer.Dispose();
        }

        public void SetWorldFocus(Vector2 focus)
        {
            SetFocus(focus);
            UpdateWorldMatrix();
        }

        public void SetWorldZoom(float zoom)
        {
            SetZoom(zoom);
            UpdateWorldMatrix();
        }

        public void SetWorldRotationUsingUpVector(Vector2 up)
        {
            SetRotationUsingUp(up);
            UpdateWorldMatrix();
        }

        public void SetWorldRotationRadiansClockwiseFromPositiveY(float angle)
        {
            SetRotationUsingAngle(angle);
            UpdateWorldMatrix();
        }

        public void SetWorldFocusAndZoom(Vector2 focus, float zoom)
        {
            SetZoom(zoom);
            SetFocus(focus);
            UpdateWorldMatrix();
        }

        public void SetWorldFocusZoomAndRotationRadiansAngleClockwiseFromPositiveY(Vector2 focus, float zoom, float angle)
        {
            SetFocus(focus);
            SetZoom(zoom);
            SetRotationUsingAngle(angle);
            UpdateWorldMatrix();
        }

        public void SetWorldFocusZoomAndRotationUsingUpVector(Vector2 focus, float zoom, Vector2 up)
        {
            SetFocus(focus);
            SetZoom(zoom);
            SetRotationUsingUp(up);
            UpdateWorldMatrix();
        }

        private void SetZoom(float zoom)
        {
            if (zoom > 0.0f)
            {
                _zoom = zoom;
            }
        }

        private void SetFocus(Vector2 focus)
        {
            _worldCameraFocus = focus;
        }

        private void SetRotationUsingUp(Vector2 up)
        {
            if (up == Vector2.Zero)
            {
                _worldCameraRotationRads = 0.0f;
            }
            else
            {
                up = Vector2.Normalize(up);
                _worldCameraRotationRads = -((float)System.Math.Atan2(up.Y, up.X) - (0.5f * (float)System.Math.PI));
            }
        }

        private void SetRotationUsingAngle(float angle)
        {
            _worldCameraRotationRads = angle;
        }

        public float GetWorldZoom()
        {
            return _zoom;
        }

        public Vector2 GetWorldFocus()
        {
            return _worldCameraFocus;
        }

        public float GetWorldClockwiseRotationRadsFromPositiveY()
        {
            return _worldCameraRotationRads;
        }

        public Vector2 GetWorldUp()
        {
            return Vector2.Transform(Vector2.UnitY, Matrix3x2.CreateRotation(-_worldCameraRotationRads));
        }

        public void SetVirtualResolution(uint width, uint height)
        {
            ValidateResolution(width, height);
            SetResolution(width, height);
            UpdateScreenMatrix();
            UpdateWorldMatrix();
        }

        private static void ValidateResolution(uint width, uint height)
        {
            if (width == 0 || height == 0)
            {
                throw new Yak2DException(string.Concat("Camera virtual resolution must be non-zero in width and height (was ", width, "x", height, ")"));
            }
        }

        private void SetResolution(uint width, uint height)
        {
            _virtualResolutionX = width;
            _virtualResolutionY = height;
        }

        public Point GetVirtualResolution()
        {
            return new Point((int)_virtualResolutionX, (int)_virtualResolutionY);
        }

        private void UpdateScreenMatrix()
        {
            _screenMatrix = Matrix4x4.CreateOrthographic(_virtualResolutionX, _virtualResolutionY, 0.0f, 1.0f);
            _buffersDirty = true;
        }

        private void UpdateWorldMatrix()
        {
            var width = _virtualResolutionX / _zoom;
            var height = _virtualResolutionY / _zoom;
            CalculateWorldMatrix(width, height, 0.0f, 1.0f);
        }

        private void CalculateWorldMatrix(float viewWidth, float viewHeight, float nearPlane, float farPlane)
        {
            var orthographicProjection = Matrix4x4.CreateOrthographic(viewWidth, viewHeight, nearPlane, farPlane);

            var translation = Matrix4x4.CreateTranslation(new Vector3(-_worldCameraFocus, 0.0f));
            var rotation = Matrix4x4.CreateRotationZ(_worldCameraRotationRads); //Need to think through why Vector2.Transform(Mat3x3 Rot) is anticlockwise and this mat4x4 is clockwise for positive angle

            _worldMatrix = Matrix4x4.Multiply(Matrix4x4.Multiply(translation, rotation), orthographicProjection);
            _buffersDirty = true;
        }

        //Uploads are deferred to the resource set read (render recording), which happens after the previous frame has completed
        private void UploadIfDirty()
        {
            if (!_buffersDirty)
            {
                return;
            }

            var world = _worldMatrix;
            var screen = _screenMatrix;
            _components.Device.UpdateBuffer(_worldViewProjectionBuffer, 0, ref world);
            _components.Device.UpdateBuffer(_worldViewProjectionBuffer, 64, ref screen);

            _buffersDirty = false;
        }
    }
}

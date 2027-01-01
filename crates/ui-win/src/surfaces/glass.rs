use super::{region::Dib, theme::*};
use std::ptr::{null, null_mut};
use windows::{
    core::{Interface, Result},
    Foundation::{Numerics::*, Size},
    Graphics::DirectX::*,
    Win32::{
        Foundation::*,
        Graphics::{
            Direct2D::{Common::*, *},
            Direct3D::*,
            Direct3D11::*,
            Dxgi::{Common::*, IDXGIDevice},
            Gdi::HDC,
        },
        System::WinRT::Composition::*,
    },
    UI::{
        Color,
        Composition::{Desktop::DesktopWindowTarget, *},
    },
};
use windows_sys::Win32::{
    Graphics::{Dwm::*, Gdi::BLENDFUNCTION},
    System::{Power::*, Registry::*},
    UI::WindowsAndMessaging::*,
};
mod effect;
type Handle = windows_sys::Win32::Foundation::HWND;

fn pt([x, y]: [f32; 2]) -> D2D_POINT_2F {
    D2D_POINT_2F { x, y }
}
fn color([r, g, b, a]: [f32; 4]) -> D2D1_COLOR_F {
    D2D1_COLOR_F { r, g, b, a }
}
fn rr([left, top, right, bottom]: [f32; 4], r: f32) -> D2D1_ROUNDED_RECT {
    D2D1_ROUNDED_RECT {
        rect: D2D_RECT_F {
            left,
            top,
            right,
            bottom,
        },
        radiusX: r,
        radiusY: r,
    }
}
pub(super) struct Canvas<'a> {
    pub dc: &'a ID2D1RenderTarget,
    pub dark: bool,
}
impl Canvas<'_> {
    pub fn brush(&self, rgba: [f32; 4]) -> Result<ID2D1SolidColorBrush> {
        unsafe { self.dc.CreateSolidColorBrush(&color(rgba), None) }
    }
    pub fn fill(&self, rect: [f32; 4], r: f32, rgba: [f32; 4]) -> Result<()> {
        unsafe {
            self.dc
                .FillRoundedRectangle(&rr(rect, r), &self.brush(rgba)?);
        }
        Ok(())
    }
    pub fn line(&self, a: [f32; 2], b: [f32; 2], width: f32, rgba: [f32; 4]) -> Result<()> {
        unsafe {
            self.dc
                .DrawLine(pt(a), pt(b), &self.brush(rgba)?, width, None);
        }
        Ok(())
    }
    pub fn circle(&self, center: [f32; 2], radius: f32, width: f32, rgba: [f32; 4]) -> Result<()> {
        let e = D2D1_ELLIPSE {
            point: pt(center),
            radiusX: radius,
            radiusY: radius,
        };
        let brush = self.brush(rgba)?;
        unsafe {
            if width == 0. {
                self.dc.FillEllipse(&e, &brush)
            } else {
                self.dc.DrawEllipse(&e, &brush, width, None)
            }
        }
        Ok(())
    }
    fn panel(&self, g: Geometry, opaque: bool) -> Result<()> {
        let s = spec(self.dark);
        let Geometry { w, h, r, scale } = g;
        self.fill([0., 0., w, h], r, if opaque { s.fallback } else { s.tint })?;
        unsafe {
            let stroke = if scale >= 2. { 0.5 } else { 1. };
            self.dc.DrawRoundedRectangle(
                &rr([0.5, 0.5, w - 0.5, h - 0.5], r - 0.5),
                &self.brush(s.frost)?,
                stroke,
                None,
            );
            let mut fade = s.spec;
            fade[3] = 0.;
            let stops = [
                (0., fade),
                (r / w, s.spec),
                (1. - r / w, s.spec),
                (1., fade),
            ]
            .map(|(position, c)| D2D1_GRADIENT_STOP {
                position,
                color: color(c),
            });
            let collection = self.dc.CreateGradientStopCollection(
                &stops,
                D2D1_GAMMA_2_2,
                D2D1_EXTEND_MODE_CLAMP,
            )?;
            let shine = self.dc.CreateLinearGradientBrush(
                &D2D1_LINEAR_GRADIENT_BRUSH_PROPERTIES {
                    startPoint: pt([0., 0.]),
                    endPoint: pt([w, 0.]),
                },
                None,
                &collection,
            )?;
            self.dc
                .DrawLine(pt([r * 0.5, 1.5]), pt([w - r * 0.5, 1.5]), &shine, 1., None);
        }
        Ok(())
    }
}
#[derive(Clone, Copy)]
pub(super) struct Geometry {
    pub w: f32,
    pub h: f32,
    pub r: f32,
    pub scale: f32,
}
impl Geometry {
    pub fn px(self, n: f32) -> i32 {
        (n * self.scale).round() as _
    }
    pub fn pad(self) -> i32 {
        self.px(SHADOW_MARGIN)
    }
    pub fn size(self) -> (i32, i32) {
        (
            self.px(self.w) + self.pad() * 2,
            self.px(self.h) + self.pad() * 2,
        )
    }
}
fn transparency(hwnd: Handle) -> bool {
    unsafe {
        let mut enabled = 1u32;
        RegGetValueW(
            HKEY_CURRENT_USER,
            windows_sys::w!(r"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"),
            windows_sys::w!("EnableTransparency"),
            RRF_RT_REG_DWORD,
            null_mut(),
            (&mut enabled as *mut u32).cast(),
            &mut 4,
        );
        let mut power: SYSTEM_POWER_STATUS = std::mem::zeroed();
        GetSystemPowerStatus(&mut power);
        let mut contrast = [size_of::<[usize; 2]>() as u32, 0, 0, 0];
        SystemParametersInfoW(
            SPI_GETHIGHCONTRAST,
            contrast[0],
            contrast.as_mut_ptr().cast(),
            0,
        );
        enabled != 0
            && contrast[1] & 1 == 0
            && power.SystemStatusFlag == 0
            && GetSystemMetrics(SM_REMOTESESSION) == 0
            && DwmSetWindowAttribute(
                hwnd,
                DWMWA_USE_HOSTBACKDROPBRUSH as _,
                (&1i32 as *const i32).cast(),
                4,
            ) >= 0
    }
}
struct Scene {
    target: DesktopWindowTarget,
    root: ContainerVisual,
    surface: ICompositionDrawingSurfaceInterop,
    _graphics: CompositionGraphicsDevice,
    _comp: Compositor,
}
impl Drop for Scene {
    fn drop(&mut self) {
        let _ = self.target.Close();
        let _ = self._comp.Close();
    }
}
fn draw_surface(
    surface: &ICompositionDrawingSurfaceInterop,
    scale: f32,
    f: impl FnOnce(&ID2D1RenderTarget) -> Result<()>,
) -> Result<()> {
    unsafe {
        let mut offset = POINT::default();
        let dc: ID2D1DeviceContext = surface.BeginDraw(None, &mut offset)?;
        dc.SetDpi(scale * 96., scale * 96.);
        dc.SetTransform(&Matrix3x2 {
            M11: 1.,
            M22: 1.,
            M31: offset.x as f32 / scale,
            M32: offset.y as f32 / scale,
            ..Default::default()
        });
        dc.Clear(Some(&color([0.; 4])));
        let result = f(&dc);
        drop(dc);
        surface.EndDraw()?;
        result
    }
}
impl Scene {
    fn new(hwnd: Handle, g: Geometry, dark: bool) -> Result<Self> {
        let comp = Compositor::new()?;
        let graphics = unsafe {
            let mut device = None;
            D3D11CreateDevice(
                None,
                D3D_DRIVER_TYPE_HARDWARE,
                HMODULE::default(),
                D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                None,
                D3D11_SDK_VERSION,
                Some(&mut device),
                None,
                None,
            )?;
            let dxgi: IDXGIDevice = device.ok_or(E_FAIL)?.cast()?;
            let d2d = D2D1CreateDevice(&dxgi, None)?;
            comp.cast::<ICompositorInterop>()?
                .CreateGraphicsDevice(&d2d)?
        };
        let brush = effect::brush(&comp, spec(dark), g.scale)?;
        let target = unsafe {
            comp.cast::<ICompositorDesktopInterop>()?
                .CreateDesktopWindowTarget(HWND(hwnd), true)?
        };
        let root = comp.CreateContainerVisual()?;
        let (w, h) = g.size();
        root.SetSize(Vector2 {
            X: w as _,
            Y: h as _,
        })?;
        let pad = g.pad() as f32;
        let offset = Vector3 {
            X: pad,
            Y: pad,
            Z: 0.,
        };
        let size = Vector2 {
            X: g.px(g.w) as _,
            Y: g.px(g.h) as _,
        };
        let sprite = || -> Result<SpriteVisual> {
            let v = comp.CreateSpriteVisual()?;
            v.SetSize(size)?;
            v.SetOffset(offset)?;
            root.Children()?.InsertAtTop(&v)?;
            Ok(v)
        };
        let layer = || -> Result<(ICompositionDrawingSurfaceInterop, CompositionSurfaceBrush)> {
            let surface = graphics.CreateDrawingSurface(
                Size {
                    Width: size.X,
                    Height: size.Y,
                },
                DirectXPixelFormat::B8G8R8A8UIntNormalized,
                DirectXAlphaMode::Premultiplied,
            )?;
            Ok((
                surface.cast()?,
                comp.CreateSurfaceBrushWithSurface(&surface)?,
            ))
        };
        for ambient in [true, false] {
            let shadow = comp.CreateDropShadow()?;
            let (mask, mask_brush) = layer()?;
            let spread = if ambient { 10. } else { 0. };
            draw_surface(&mask, g.scale, |dc| {
                Canvas { dc, dark }.fill(
                    [spread, spread, g.w - spread, g.h - spread],
                    (g.r - spread).max(1.),
                    [1.; 4],
                )
            })?;
            shadow.SetMask(&mask_brush)?;
            shadow.SetColor(if dark {
                Color {
                    A: 255,
                    R: 0,
                    G: 0,
                    B: 0,
                }
            } else {
                Color {
                    A: 255,
                    R: 20,
                    G: 26,
                    B: 40,
                }
            })?;
            let (blur, opacity) = match (ambient, dark) {
                (true, true) => (32., 0.70),
                (true, false) => (24., 0.25),
                (false, true) => (2., 0.40),
                _ => (2., 0.08),
            };
            shadow.SetBlurRadius(blur * g.scale)?;
            shadow.SetOpacity(opacity)?;
            shadow.SetOffset(Vector3 {
                X: 0.,
                Y: g.scale * if ambient { 12. } else { 1. },
                Z: 0.,
            })?;
            sprite()?.SetShadow(&shadow)?;
        }
        let geom = comp.CreateRoundedRectangleGeometry()?;
        geom.SetSize(size)?;
        geom.SetCornerRadius(Vector2 {
            X: g.r * g.scale,
            Y: g.r * g.scale,
        })?;
        let clip = comp.CreateGeometricClipWithGeometry(&geom)?;
        let backdrop = sprite()?;
        backdrop.SetClip(&clip)?;
        backdrop.SetBrush(&brush)?;
        let (surface, content) = layer()?;
        let panel = sprite()?;
        panel.SetBrush(&content)?;
        panel.SetClip(&clip)?;
        target.SetRoot(&root)?;
        Ok(Self {
            target,
            root,
            surface,
            _graphics: graphics,
            _comp: comp,
        })
    }
}
pub(super) struct Glass {
    scene: Option<Scene>,
    hwnd: Handle,
    g: Geometry,
    dark: bool,
}
impl Glass {
    #[cfg(test)]
    pub fn composed(&self) -> bool {
        self.scene.is_some()
    }
    #[cfg(test)]
    pub fn force_opaque(&mut self) {
        self.scene = None;
    }
    pub fn retheme(&mut self, dark: bool, hwnd: Handle) {
        self.scene = None;
        *self = Self::new(hwnd, self.g, dark);
    }
    pub fn new(hwnd: Handle, g: Geometry, dark: bool) -> Self {
        unsafe {
            let style = GetWindowLongW(hwnd, GWL_EXSTYLE) as u32;
            SetWindowLongW(
                hwnd,
                GWL_EXSTYLE,
                (if style & WS_EX_TRANSPARENT != 0 {
                    style | WS_EX_LAYERED | WS_EX_NOREDIRECTIONBITMAP
                } else {
                    (style & !WS_EX_LAYERED) | WS_EX_NOREDIRECTIONBITMAP
                }) as _,
            );
        }
        let scene = if transparency(hwnd) {
            Scene::new(hwnd, g, dark)
                .inspect_err(|err| {
                    #[cfg(debug_assertions)]
                    eprintln!("Margin: Composition unavailable, using layered D2D. {err}");
                    #[cfg(not(debug_assertions))]
                    let _ = err;
                })
                .ok()
        } else {
            None
        };
        Self {
            scene,
            hwnd,
            g,
            dark,
        }
    }
    pub fn draw(&mut self, alpha: f32, f: impl Fn(&Canvas) -> Result<()>) -> Result<()> {
        let g = self.g;
        if let Some(scene) = &self.scene {
            let _ = scene.root.SetOpacity(alpha);
            let _ = scene.root.SetOffset(Vector3 {
                X: 0.,
                Y: 4. * g.scale * (1. - alpha),
                Z: 0.,
            });
            if draw_surface(&scene.surface, g.scale, |dc| {
                let c = Canvas {
                    dc,
                    dark: self.dark,
                };
                c.panel(g, false)?;
                f(&c)
            })
            .is_ok()
            {
                return Ok(());
            }
            self.scene = None;
        }
        // Software D2D into a premultiplied top-down DIB. Only the rounded edge is translucent.
        unsafe {
            let style = GetWindowLongW(self.hwnd, GWL_EXSTYLE) as u32;
            SetWindowLongW(
                self.hwnd,
                GWL_EXSTYLE,
                ((style & !WS_EX_NOREDIRECTIONBITMAP) | WS_EX_LAYERED) as _,
            );
            let (w, h) = g.size();
            let buffer = Dib::new(w, h).ok_or(E_OUTOFMEMORY)?;
            let factory: ID2D1Factory = D2D1CreateFactory(D2D1_FACTORY_TYPE_SINGLE_THREADED, None)?;
            let dc = factory.CreateDCRenderTarget(&D2D1_RENDER_TARGET_PROPERTIES {
                pixelFormat: D2D1_PIXEL_FORMAT {
                    format: DXGI_FORMAT_B8G8R8A8_UNORM,
                    alphaMode: D2D1_ALPHA_MODE_PREMULTIPLIED,
                },
                ..Default::default()
            })?;
            dc.BindDC(
                HDC(buffer.dc),
                &RECT {
                    left: 0,
                    top: 0,
                    right: w,
                    bottom: h,
                },
            )?;
            dc.SetDpi(g.scale * 96., g.scale * 96.);
            dc.BeginDraw();
            dc.Clear(Some(&color([0.; 4])));
            dc.SetTransform(&Matrix3x2 {
                M11: 1.,
                M22: 1.,
                M31: SHADOW_MARGIN,
                M32: SHADOW_MARGIN,
                ..Default::default()
            });
            let c = Canvas {
                dc: &dc,
                dark: self.dark,
            };
            c.panel(g, true)?;
            f(&c)?;
            dc.EndDraw(None, None)?;
            let blend = BLENDFUNCTION {
                BlendOp: 0,
                BlendFlags: 0,
                SourceConstantAlpha: (alpha * 255.) as _,
                AlphaFormat: 1,
            };
            if UpdateLayeredWindow(
                self.hwnd,
                null_mut(),
                null(),
                &windows_sys::Win32::Foundation::SIZE { cx: w, cy: h },
                buffer.dc,
                &windows_sys::Win32::Foundation::POINT { x: 0, y: 0 },
                0,
                &blend,
                ULW_ALPHA,
            ) == 0
            {
                return Err(windows::core::Error::from_win32());
            }
        }
        Ok(())
    }
}

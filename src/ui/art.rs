//! Cove's illustrative launchers. The real Dock uses Shell artwork.
use super::*;
pub fn illustration(i: usize) -> Option<Image> {
    let mut c = Canvas::new(256, 256, 2.56).ok()?;
    c.begin(Point::default());
    let r = rect(3., 2., 94., 94.);
    let tile = |r: Rect, rad: f32, a: Color, b: Color| {
        c.fill(r.offset(0., 2.), rad, alpha(0xff101b38, 66));
        c.gradient(
            r,
            rad,
            (r.x + r.w * 0.22, r.y),
            (r.x + r.w * 0.68, r.bottom()),
            &[(0., a), (1., b)],
        );
        c.border(r.inset(0.5), rad - 0.5, 1.15, alpha(WHITE, 141))
    };
    match i {
        0 => {
            tile(rect(5., 6., 40., 49.), 10., 0xffffce4f, 0xffec921b);
            c.polygon(&[(34., 7.), (44., 8.), (56., 21.), (33., 21.)], 0xffffc646);
            tile(rect(5., 17., 90., 63.), 10., 0xffffc546, 0xffe27a09);
            tile(rect(11., 24., 78., 51.), 7., WHITE, 0xffa2eaff);
            tile(rect(9., 31., 82., 46.), 7., 0xff90ebff, 0xff1379df);
            tile(rect(4., 41., 92., 52.), 10., 0xffffef8c, 0xffffae16);
        }
        1 => {
            tile(r, 23., WHITE, 0xffd7e8ff);
            tile(rect(9., 8., 82., 82.), 41., 0xff39d9ff, 0xff1550d4);
            for j in 0..24 {
                let (y, x) = (std::f32::consts::TAU * j as f32 / 24.).sin_cos();
                let len = if j % 3 == 0 { 30. } else { 34. };
                c.line(
                    50. + x * len,
                    49. + y * len,
                    50. + x * 37.,
                    49. + y * 37.,
                    if j % 3 == 0 { 2.3 } else { 1.5 },
                    alpha(WHITE, 226),
                )
            }
            c.polygon(
                &[(22., 79.), (42., 42.), (78., 23.), (58., 58.)],
                0x6e092863,
            );
            c.polygon(&[(22., 77.), (42., 41.), (58., 57.)], WHITE);
            c.polygon(&[(22., 77.), (50., 49.), (58., 57.)], 0xffa4c7e6);
            c.polygon(&[(78., 21.), (42., 41.), (58., 57.)], 0xffff593c);
            c.polygon(&[(78., 21.), (50., 49.), (58., 57.)], 0xffd81d40);
            c.dot(50., 49., 4.1, WHITE);
        }
        2 => {
            tile(r, 23., 0xff126dff, 0xffffb281);
            c.vertical(rect(50., 20., 31., 31.), 15.5, 0xfffff9c8, 0xffffad4e);
            c.polygon(
                &[
                    (3., 48.),
                    (22., 33.),
                    (56., 59.),
                    (82., 42.),
                    (97., 56.),
                    (97., 69.),
                    (3., 69.),
                ],
                0xffa18ae4,
            );
            c.polygon(
                &[
                    (3., 70.),
                    (23., 56.),
                    (44., 67.),
                    (70., 55.),
                    (97., 71.),
                    (97., 73.),
                    (3., 73.),
                ],
                0xff6845bb,
            );
            c.vertical(rect(8., 64., 83., 23.), 9., 0xffffbb9f, 0xff6263db);
            c.line(53., 69., 75., 69., 2.6, 0xffffefbc);
            c.line(57., 75., 69., 75., 2.8, 0xffffcba7);
            let mut coast = vec![(3., 46.), (30., 69.), (57., 83.), (97., 62.), (97., 73.)];
            for n in 0..=36 {
                let (y, x) = (std::f32::consts::PI * n as f32 / 36.).sin_cos();
                coast.push((if x > 0. { 74. } else { 26. } + x * 23., 73. + y * 23.))
            }
            c.polygon(&coast, 0xff1a277b);
            c.border(r.inset(0.5), 22.5, 1., alpha(WHITE, 110))
        }
        3 => {
            tile(r, 23., 0xffff755e, 0xffea005c);
            c.polygon(&[(34., 28.), (76., 19.), (76., 34.), (34., 43.)], WHITE);
            for (x, y) in [(37.5, 32.), (72.5, 24.)] {
                c.fill(rect(x - 3.5, y, 7., 38.), 0., WHITE);
                c.vertical(rect(x - 19.5, y + 29., 23., 18.), 9., WHITE, 0xffffedf5);
            }
        }
        4 => {
            tile(r, 23., 0xff384c64, 0xff071226);
            for ((x, y), (xx, yy), ink, w) in [
                ((23., 32.), (41., 49.), WHITE, 7.),
                ((41., 49.), (23., 66.), WHITE, 7.),
                ((50., 67.), (76., 67.), 0xff56e0fd, 6.),
            ] {
                c.line(x, y, xx, yy, w, ink);
                c.dot(x, y, w / 2., ink);
                c.dot(xx, yy, w / 2., ink);
            }
        }
        _ => {
            tile(r, 23., WHITE, 0xffe9edfa);
            c.push_clip(rect(0., 0., 100., 32.));
            c.gradient(
                r,
                23.,
                (0., 2.),
                (0., 32.),
                &[(0., 0xffff6853), (1., 0xffe91d38)],
            );
            c.pop_clip();
            c.text(
                "JUN",
                rect(0., 3., 100., 26.),
                19.,
                Face::Bold,
                Align::Center,
                WHITE,
            );
            c.text(
                "12",
                rect(0., 28., 100., 65.),
                55.,
                Face::Bold,
                Align::Center,
                0xff19203a,
            );
        }
    }
    c.end().ok()?;
    Some(c.snapshot())
}

// Draws the three pattern wallpapers (circuit, grid, dots) in the app's purple theme, 1920x1080 plus 320x180 thumbnails.
// Deterministic: the same output every run. macOS only (CoreGraphics).
// Usage: swift tools/make-patterns.swift <wallpapers folder>   (writes pattern-*.jpg there and in thumbs/)
import CoreGraphics
import Foundation
import ImageIO
import UniformTypeIdentifiers

let W = 1920, H = 1080
let bg = (0.059, 0.039, 0.122)       // theme Bg
let accent = (0.545, 0.361, 0.965)   // theme Accent #8B5CF6

// Small fixed-seed generator so the circuit comes out the same every time.
struct Rng { var s: UInt64; mutating func next() -> Double { s = s &* 6364136223846793005 &+ 1442695040888963407; return Double(s >> 11) / Double(1 << 53) } }

func canvas() -> CGContext {
    let ctx = CGContext(data: nil, width: W, height: H, bitsPerComponent: 8, bytesPerRow: 0, space: CGColorSpace(name: CGColorSpace.sRGB)!,
                        bitmapInfo: CGImageAlphaInfo.noneSkipLast.rawValue)!
    ctx.setFillColor(red: bg.0, green: bg.1, blue: bg.2, alpha: 1)
    ctx.fill(CGRect(x: 0, y: 0, width: W, height: H))
    // A soft glow at the upper right, like the theme's own backdrop.
    let glow = CGGradient(colorsSpace: CGColorSpace(name: CGColorSpace.sRGB)!,
                          colors: [CGColor(red: accent.0, green: accent.1, blue: accent.2, alpha: 0.30), CGColor(red: accent.0, green: accent.1, blue: accent.2, alpha: 0)] as CFArray,
                          locations: [0, 1])!
    ctx.drawRadialGradient(glow, startCenter: CGPoint(x: 1420, y: 860), startRadius: 0, endCenter: CGPoint(x: 1420, y: 860), endRadius: 900, options: [])
    return ctx
}

func line(_ ctx: CGContext, _ a: Double) { ctx.setStrokeColor(red: accent.0, green: accent.1, blue: accent.2, alpha: a) }
func dot(_ ctx: CGContext, _ x: Double, _ y: Double, _ r: Double, _ a: Double) {
    ctx.setFillColor(red: accent.0, green: accent.1, blue: accent.2, alpha: a)
    ctx.fillEllipse(in: CGRect(x: x - r, y: y - r, width: 2 * r, height: 2 * r))
}

func grid(_ ctx: CGContext) {
    line(ctx, 0.16); ctx.setLineWidth(1)
    for x in stride(from: 0, through: W, by: 64) { ctx.move(to: CGPoint(x: x, y: 0)); ctx.addLine(to: CGPoint(x: x, y: H)) }
    for y in stride(from: 0, through: H, by: 64) { ctx.move(to: CGPoint(x: 0, y: y)); ctx.addLine(to: CGPoint(x: W, y: y)) }
    ctx.strokePath()
    line(ctx, 0.28); ctx.setLineWidth(1.5)
    for x in stride(from: 0, through: W, by: 256) { ctx.move(to: CGPoint(x: x, y: 0)); ctx.addLine(to: CGPoint(x: x, y: H)) }
    for y in stride(from: 0, through: H, by: 256) { ctx.move(to: CGPoint(x: 0, y: y)); ctx.addLine(to: CGPoint(x: W, y: y)) }
    ctx.strokePath()
}

func dots(_ ctx: CGContext) {
    for y in stride(from: 24, to: H, by: 48) {
        for x in stride(from: 24, to: W, by: 48) {
            let d = hypot(Double(x) - 1420, Double(y) - 860) / 1400      // brighter near the glow
            dot(ctx, Double(x), Double(y), 2.2, max(0.10, 0.45 - 0.35 * d))
        }
    }
}

func circuit(_ ctx: CGContext) {
    var rng = Rng(s: 20261218)
    let step = 48.0
    ctx.setLineWidth(2); ctx.setLineCap(.round); ctx.setLineJoin(.round)
    for _ in 0..<70 {
        var x = (rng.next() * Double(W) / step).rounded() * step
        var y = (rng.next() * Double(H) / step).rounded() * step
        let a = 0.14 + rng.next() * 0.22
        let start = (x, y)
        line(ctx, a)
        ctx.move(to: CGPoint(x: x, y: y))
        var horizontal = rng.next() < 0.5
        for _ in 0..<(2 + Int(rng.next() * 4)) {
            let len = (1 + (rng.next() * 6).rounded()) * step * (rng.next() < 0.5 ? -1 : 1)
            if horizontal { x += len } else { y += len }
            ctx.addLine(to: CGPoint(x: x, y: y))
            horizontal.toggle()
        }
        ctx.strokePath()   // before the dots: filling a dot replaces the current path
        dot(ctx, start.0, start.1, 4, a + 0.1)
        dot(ctx, x, y, 5, a + 0.15)
    }
}

func save(_ image: CGImage, _ url: URL) {
    let dest = CGImageDestinationCreateWithURL(url as CFURL, UTType.jpeg.identifier as CFString, 1, nil)!
    CGImageDestinationAddImage(dest, image, [kCGImageDestinationLossyCompressionQuality: 0.9] as CFDictionary)
    precondition(CGImageDestinationFinalize(dest), "could not write \(url.path)")
}

func thumb(_ image: CGImage) -> CGImage {
    let ctx = CGContext(data: nil, width: 320, height: 180, bitsPerComponent: 8, bytesPerRow: 0, space: CGColorSpace(name: CGColorSpace.sRGB)!,
                        bitmapInfo: CGImageAlphaInfo.noneSkipLast.rawValue)!
    ctx.interpolationQuality = .high
    ctx.draw(image, in: CGRect(x: 0, y: 0, width: 320, height: 180))
    return ctx.makeImage()!
}

let out = URL(fileURLWithPath: CommandLine.arguments.count > 1 ? CommandLine.arguments[1] : "app/res/wallpapers")
try FileManager.default.createDirectory(at: out.appendingPathComponent("thumbs"), withIntermediateDirectories: true)
for (name, draw) in [("pattern-circuit", circuit), ("pattern-grid", grid), ("pattern-dots", dots)] as [(String, (CGContext) -> Void)] {
    let ctx = canvas(); draw(ctx)
    let image = ctx.makeImage()!
    save(image, out.appendingPathComponent(name + ".jpg"))
    save(thumb(image), out.appendingPathComponent("thumbs/" + name + ".jpg"))
    print(name)
}

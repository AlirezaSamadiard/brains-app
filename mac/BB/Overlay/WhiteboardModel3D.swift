//
//  WhiteboardModel3D.swift
//  BB
//
//  Small rotatable 3D models on the whiteboard card. A model is a list of named
//  parts made of simple shapes (Resources/models.json, or built by the AI for
//  things that aren't in the library). Labels follow their parts as you drag.
//
//  Power: SceneKit draws only while something moves. A model that's just sitting
//  there costs nothing, and the whole scene is thrown away when the card closes.
//

import AppKit
import SceneKit
import SwiftUI

// MARK: - Spec

struct WhiteboardModelSpec: Equatable {
    struct Part {
        let id: String
        let english: String
        let persian: String
        let color: String
        let isShell: Bool
        let anchor: SIMD3<Float>?
        let shapes: [[String: Any]]
        /// A model made from a real picture: its mesh and its skin.
        var mesh: WhiteboardMesh?
        var skin: CGImage?
    }
    let name: String
    let description: String
    let keywords: String
    let yaw: Float
    let pitch: Float
    let parts: [Part]

    /// True for a model made from a real picture: one solid object, no parts to pull apart.
    var isFromPicture: Bool { parts.first?.skin != nil }

    /// A model built from a real picture.
    init(name: String, title: String, cutout: ObjectCutout) {
        self.name = name
        description = title
        keywords = ""
        yaw = -16
        pitch = 6
        parts = [Part(id: "object", english: title, persian: title, color: "white", isShell: false, anchor: nil, shapes: [],
                      mesh: ReliefBuilder.mesh(for: cutout), skin: cutout.image)]
    }

    static func == (lhs: WhiteboardModelSpec, rhs: WhiteboardModelSpec) -> Bool {
        lhs.name == rhs.name && lhs.parts.map(\.id) == rhs.parts.map(\.id)
    }

    static let library: [String: WhiteboardModelSpec] = {
        var fileURL = Bundle.main.url(forResource: "models", withExtension: "json")
        if fileURL == nil, let previewFolder = ProcessInfo.processInfo.environment["BB_PREVIEW_RESOURCES"] {
            fileURL = URL(fileURLWithPath: previewFolder).appendingPathComponent("models.json")
        }
        guard let fileURL, let data = try? Data(contentsOf: fileURL),
              let json = try? JSONSerialization.jsonObject(with: data) as? [String: [String: Any]] else { return [:] }
        var models: [String: WhiteboardModelSpec] = [:]
        for (name, value) in json {
            if let spec = WhiteboardModelSpec(name: name, json: value) { models[name] = spec }
        }
        return models
    }()

    /// Short list for the model: "heart (the human heart; words): aorta, …".
    static var catalogForPrompt: String {
        library.values.sorted { $0.name < $1.name }.map { spec in
            "- \(spec.name) (\(spec.description); \(spec.keywords)): " + spec.parts.map(\.id).joined(separator: ", ")
        }.joined(separator: "\n")
    }

    /// A library model by exact name, or by one of its keywords.
    static func find(_ rawName: String) -> WhiteboardModelSpec? {
        let name = rawName.lowercased().trimmingCharacters(in: .whitespaces)
        if let exact = library[name.replacingOccurrences(of: " ", with: "_")] { return exact }
        return library.values.sorted { $0.name < $1.name }.first { spec in
            spec.keywords.lowercased().split(separator: " ").contains { $0 == name }
        }
    }

    /// Reads one model: from the library, or as the AI wrote it. The AI's copy is
    /// checked and capped, so a bad reply can't make anything huge or broken.
    init?(name: String, json: [String: Any]) {
        self.name = name
        description = json["en"] as? String ?? name
        keywords = json["keywords"] as? String ?? ""
        yaw = (json["yaw"] as? NSNumber)?.floatValue ?? -25
        pitch = (json["pitch"] as? NSNumber)?.floatValue ?? 18
        var parsed: [Part] = []
        var shapeBudget = 400
        for raw in (json["parts"] as? [[String: Any]] ?? []).prefix(24) {
            let label = (raw["en"] as? String) ?? (raw["label"] as? String) ?? (raw["id"] as? String) ?? ""
            var shapes = (raw["shapes"] as? [[String: Any]] ?? []).filter { WhiteboardMesh.knownShapes.contains(($0["s"] as? String) ?? "") }
            shapes = Array(shapes.prefix(shapeBudget))
            shapeBudget -= shapes.count
            guard !shapes.isEmpty else { continue }
            var anchor: SIMD3<Float>?
            if let at = raw["at"] as? [NSNumber], at.count == 3 { anchor = SIMD3(at[0].floatValue, at[1].floatValue, at[2].floatValue) }
            parsed.append(Part(id: ((raw["id"] as? String) ?? label).lowercased(), english: label, persian: (raw["fa"] as? String) ?? label,
                               color: (raw["color"] as? String ?? "gray").lowercased(), isShell: raw["shell"] as? Bool ?? false, anchor: anchor, shapes: shapes))
        }
        guard !parsed.isEmpty else { return nil }
        parts = parsed
    }

    /// The parts to label: those asked for, or all of them.
    func selectedParts(labels: [String]) -> [Part] {
        let wanted = labels.map { $0.lowercased() }
        let matched = wanted.compactMap { label in
            parts.first { $0.id == label } ?? parts.first { $0.id.contains(label) || label.contains($0.id) || $0.english.lowercased() == label }
        }
        var seen = Set<String>()
        let unique = matched.filter { seen.insert($0.id).inserted }
        return Array((unique.isEmpty ? parts : unique).prefix(10))
    }
}

// MARK: - Meshes

/// Turns the simple shapes into triangles. The Windows app has the same code
/// (BB.Core/Sketching/ModelMesh.cs), so both draw exactly the same model.
struct WhiteboardMesh {
    static let knownShapes: Set<String> = ["sphere", "box", "cylinder", "torus", "tube", "lathe", "extrude"]
    var positions: [SIMD3<Float>] = []
    var normals: [SIMD3<Float>] = []
    var indices: [UInt32] = []
    var uvs: [SIMD2<Float>] = []

    /// Normals for a mesh built from triangles, averaged at shared corners.
    mutating func computeSmoothNormals() {
        var totals = [SIMD3<Float>](repeating: .zero, count: positions.count)
        for triangle in stride(from: 0, to: indices.count - 2, by: 3) {
            let a = Int(indices[triangle]), b = Int(indices[triangle + 1]), c = Int(indices[triangle + 2])
            let face = simd_cross(positions[b] - positions[a], positions[c] - positions[a])
            totals[a] += face; totals[b] += face; totals[c] += face
        }
        normals = totals.map { simd_length($0) > 0.0000001 ? simd_normalize($0) : SIMD3(0, 0, 1) }
    }

    private static func floats(_ raw: Any?) -> [Float] { (raw as? [Any])?.map { ($0 as? NSNumber)?.floatValue ?? 0 } ?? [] }
    private static func number(_ raw: Any?, _ fallback: Float = 0) -> Float { (raw as? NSNumber)?.floatValue ?? fallback }
    private static func clampSize(_ value: Float) -> Float { max(0.0005, min(1000, abs(value))) }

    mutating func add(shape: [String: Any]) {
        var piece = WhiteboardMesh()
        let kind = shape["s"] as? String ?? ""
        switch kind {
        case "sphere": piece.addSphere(radius: Self.clampSize(Self.number(shape["r"], 1)))
        case "box":
            let size = Self.floats(shape["size"])
            guard size.count == 3 else { return }
            piece.addBox(size: SIMD3(Self.clampSize(size[0]), Self.clampSize(size[1]), Self.clampSize(size[2])), round: Self.number(shape["round"]))
        case "cylinder":
            let radius = Self.clampSize(Self.number(shape["r"], 1))
            piece.addCylinder(bottomRadius: radius, topRadius: abs(Self.number(shape["r2"], radius)), height: Self.clampSize(Self.number(shape["h"], 1)))
        case "torus": piece.addTorus(radius: Self.clampSize(Self.number(shape["r"], 1)), tube: Self.clampSize(Self.number(shape["tube"], 0.1)))
        case "tube":
            let points = (shape["points"] as? [[NSNumber]] ?? []).filter { $0.count == 3 }.map { SIMD3($0[0].floatValue, $0[1].floatValue, $0[2].floatValue) }
            guard points.count >= 2 else { return }
            piece.addTube(points: Array(points.prefix(64)), radius: Self.clampSize(Self.number(shape["r"], 0.1)))
        case "lathe":
            let profile = (shape["profile"] as? [[NSNumber]] ?? []).filter { $0.count == 2 }.map { SIMD2($0[0].floatValue, $0[1].floatValue) }
            guard profile.count >= 2 else { return }
            piece.addLathe(profile: Array(profile.prefix(64)), sweepDegrees: Self.number(shape["sweep"], 360))
        case "extrude":
            let outline = (shape["outline"] as? [[NSNumber]] ?? []).filter { $0.count == 2 }.map { SIMD2($0[0].floatValue, $0[1].floatValue) }
            guard outline.count >= 3 else { return }
            piece.addExtrusion(outline: Array(outline.prefix(64)), depth: Self.clampSize(Self.number(shape["depth"], 0.2)))
        default: return
        }
        let scale = Self.floats(shape["scale"])
        let rotation = Self.floats(shape["rot"])
        let offset = Self.floats(shape["p"])
        piece.transform(scale: scale.count == 3 ? SIMD3(scale[0], scale[1], scale[2]) : SIMD3(1, 1, 1),
                        rotationDegrees: rotation.count == 3 ? SIMD3(rotation[0], rotation[1], rotation[2]) : .zero,
                        offset: offset.count == 3 ? SIMD3(offset[0], offset[1], offset[2]) : .zero)
        append(piece)
    }

    private mutating func append(_ other: WhiteboardMesh) {
        let start = UInt32(positions.count)
        positions += other.positions
        normals += other.normals
        indices += other.indices.map { $0 + start }
    }

    private mutating func transform(scale: SIMD3<Float>, rotationDegrees: SIMD3<Float>, offset: SIMD3<Float>) {
        let radians = rotationDegrees * .pi / 180
        func rotate(_ v: SIMD3<Float>) -> SIMD3<Float> {
            var r = v
            let (cx, sx) = (cos(radians.x), sin(radians.x))
            r = SIMD3(r.x, cx * r.y - sx * r.z, sx * r.y + cx * r.z)
            let (cy, sy) = (cos(radians.y), sin(radians.y))
            r = SIMD3(cy * r.x + sy * r.z, r.y, -sy * r.x + cy * r.z)
            let (cz, sz) = (cos(radians.z), sin(radians.z))
            return SIMD3(cz * r.x - sz * r.y, sz * r.x + cz * r.y, r.z)
        }
        for index in positions.indices {
            positions[index] = rotate(positions[index] * scale) + offset
            normals[index] = simd_normalize(rotate(normals[index] / scale))
        }
    }

    private mutating func addGrid(rows: Int, columns: Int, closeColumns: Bool = false, vertex: (Int, Int) -> (SIMD3<Float>, SIMD3<Float>)) {
        let start = UInt32(positions.count)
        for row in 0...rows {
            for column in 0...columns {
                let (position, normal) = vertex(row, column)
                positions.append(position)
                normals.append(normal)
            }
        }
        let stride = UInt32(columns + 1)
        for row in 0..<UInt32(rows) {
            for column in 0..<UInt32(columns) {
                let a = start + row * stride + column, b = a + 1, c = a + stride, d = c + 1
                indices += [a, c, b, b, c, d]
            }
        }
    }

    private mutating func addSphere(radius: Float) {
        addGrid(rows: 16, columns: 28) { row, column in
            let theta = Float(row) / 16 * .pi, phi = Float(column) / 28 * 2 * .pi
            let normal = SIMD3(sin(theta) * cos(phi), cos(theta), sin(theta) * sin(phi))
            return (normal * radius, normal)
        }
    }

    private mutating func addBox(size: SIMD3<Float>, round: Float) {
        let half = size / 2
        let corner = max(0, min(round, min(half.x, min(half.y, half.z))))
        // Each face is a grid, dense at the edges when the corners are rounded.
        let axes: [(SIMD3<Float>, SIMD3<Float>, SIMD3<Float>)] = [
            (SIMD3(1, 0, 0), SIMD3(0, 1, 0), SIMD3(0, 0, 1)), (SIMD3(-1, 0, 0), SIMD3(0, 0, 1), SIMD3(0, 1, 0)),
            (SIMD3(0, 1, 0), SIMD3(0, 0, 1), SIMD3(1, 0, 0)), (SIMD3(0, -1, 0), SIMD3(1, 0, 0), SIMD3(0, 0, 1)),
            (SIMD3(0, 0, 1), SIMD3(1, 0, 0), SIMD3(0, 1, 0)), (SIMD3(0, 0, -1), SIMD3(0, 1, 0), SIMD3(1, 0, 0))
        ]
        func stops(_ extent: Float) -> [Float] {
            guard corner > 0 else { return [-extent, extent] }
            let edge: [Float] = [0, 0.35, 0.7, 1]
            return edge.map { -extent + corner * $0 } + edge.reversed().map { extent - corner * $0 }
        }
        for (normal, u, v) in axes {
            let uExtent = simd_dot(simd_abs(u), half), vExtent = simd_dot(simd_abs(v), half), nExtent = simd_dot(simd_abs(normal), half)
            let uStops = stops(uExtent), vStops = stops(vExtent)
            addGrid(rows: uStops.count - 1, columns: vStops.count - 1) { row, column in
                let point = u * uStops[row] + v * vStops[column] + normal * nExtent
                guard corner > 0 else { return (point, normal) }
                let inner = simd_clamp(point, -(half - corner), half - corner)
                let direction = simd_normalize(point - inner)
                return (inner + direction * corner, direction)
            }
        }
    }

    private mutating func addDisc(center: SIMD3<Float>, radius: Float, normal: SIMD3<Float>, segments: Int = 36) {
        let start = UInt32(positions.count)
        positions.append(center)
        normals.append(normal)
        for index in 0...segments {
            let angle = Float(index) / Float(segments) * 2 * .pi
            positions.append(center + SIMD3(cos(angle) * radius, 0, sin(angle) * radius))
            normals.append(normal)
        }
        for index in 0..<UInt32(segments) { indices += [start, start + 1 + index, start + 2 + index] }
    }

    private mutating func addCylinder(bottomRadius: Float, topRadius: Float, height: Float) {
        let half = height / 2
        let slope = (bottomRadius - topRadius) / max(height, 0.0001)
        addGrid(rows: 1, columns: 36) { row, column in
            let angle = Float(column) / 36 * 2 * .pi
            let radius = row == 0 ? topRadius : bottomRadius
            let y = row == 0 ? half : -half
            return (SIMD3(cos(angle) * radius, y, sin(angle) * radius), simd_normalize(SIMD3(cos(angle), slope, sin(angle))))
        }
        addDisc(center: SIMD3(0, half, 0), radius: topRadius, normal: SIMD3(0, 1, 0))
        addDisc(center: SIMD3(0, -half, 0), radius: bottomRadius, normal: SIMD3(0, -1, 0))
    }

    private mutating func addTorus(radius: Float, tube: Float) {
        addGrid(rows: 72, columns: 12) { row, column in
            let around = Float(row) / 72 * 2 * .pi, across = Float(column) / 12 * 2 * .pi
            let ringCenter = SIMD3(cos(around), 0, sin(around))
            let normal = ringCenter * cos(across) + SIMD3(0, sin(across), 0)
            return (ringCenter * radius + normal * tube, normal)
        }
    }

    /// A round pipe through the points, smoothed into a curve.
    private mutating func addTube(points: [SIMD3<Float>], radius: Float) {
        var path: [SIMD3<Float>] = []
        let count = points.count
        if count == 2 {
            path = points
        } else {
            for index in 0..<(count - 1) {
                let p0 = points[max(index - 1, 0)], p1 = points[index], p2 = points[index + 1], p3 = points[min(index + 2, count - 1)]
                for step in 0..<8 {
                    let t = Float(step) / 8, t2 = t * t, t3 = t2 * t
                    let a = 2 * p1 + (p2 - p0) * t
                    let b = (2 * p0 - 5 * p1 + 4 * p2 - p3) * t2
                    let c = (3 * p1 - p0 - 3 * p2 + p3) * t3
                    path.append((a + b + c) * 0.5)
                }
            }
            path.append(points[count - 1])
        }
        // Keep the ring from twisting along the pipe.
        var tangent = simd_normalize(path[1] - path[0])
        var side = simd_cross(tangent, abs(tangent.y) < 0.9 ? SIMD3<Float>(0, 1, 0) : SIMD3<Float>(1, 0, 0))
        side = simd_normalize(side)
        var frames: [(SIMD3<Float>, SIMD3<Float>)] = []
        for index in path.indices {
            let next = index + 1 < path.count ? path[index + 1] : path[index]
            let previous = index > 0 ? path[index - 1] : path[index]
            let direction = next - previous
            if simd_length(direction) > 0.00001 { tangent = simd_normalize(direction) }
            side = simd_normalize(side - tangent * simd_dot(side, tangent))
            frames.append((side, simd_cross(tangent, side)))
        }
        addGrid(rows: path.count - 1, columns: 14) { row, column in
            let angle = Float(column) / 14 * 2 * .pi
            let normal = frames[row].0 * cos(angle) + frames[row].1 * sin(angle)
            return (path[row] + normal * radius, normal)
        }
        // Rounded ends.
        var cap = WhiteboardMesh()
        cap.addSphere(radius: radius)
        for end in [path[0], path[path.count - 1]] {
            var placed = cap
            placed.positions = placed.positions.map { $0 + end }
            append(placed)
        }
    }

    /// A profile of (radius, height) spun around the vertical axis.
    private mutating func addLathe(profile: [SIMD2<Float>], sweepDegrees: Float) {
        let sweep = max(1, min(360, sweepDegrees)) * .pi / 180
        let columns = max(6, Int(44 * sweep / (2 * .pi)))
        addGrid(rows: profile.count - 1, columns: columns) { row, column in
            let angle = Float(column) / Float(columns) * sweep
            let previous = profile[max(row - 1, 0)], next = profile[min(row + 1, profile.count - 1)]
            let along = next - previous
            let normal2D = simd_length(along) > 0.00001 ? simd_normalize(SIMD2(along.y, -along.x)) : SIMD2<Float>(1, 0)
            let point = profile[row]
            return (SIMD3(cos(angle) * point.x, point.y, sin(angle) * point.x), SIMD3(cos(angle) * normal2D.x, normal2D.y, sin(angle) * normal2D.x))
        }
    }

    private mutating func addExtrusion(outline: [SIMD2<Float>], depth: Float) {
        var polygon = outline
        var area: Float = 0
        for index in polygon.indices {
            let a = polygon[index], b = polygon[(index + 1) % polygon.count]
            area += a.x * b.y - b.x * a.y
        }
        if area < 0 { polygon.reverse() }
        let half = depth / 2
        let triangles = Self.triangulate(polygon)
        for (z, normal, flips) in [(half, SIMD3<Float>(0, 0, 1), false), (-half, SIMD3<Float>(0, 0, -1), true)] {
            let start = UInt32(positions.count)
            for point in polygon {
                positions.append(SIMD3(point.x, point.y, z))
                normals.append(normal)
            }
            for triangle in triangles {
                indices += flips ? [start + triangle.0, start + triangle.2, start + triangle.1] : [start + triangle.0, start + triangle.1, start + triangle.2]
            }
        }
        for index in polygon.indices {
            let a = polygon[index], b = polygon[(index + 1) % polygon.count]
            let edge = b - a
            guard simd_length(edge) > 0.00001 else { continue }
            let normal = simd_normalize(SIMD3(edge.y, -edge.x, 0))
            let start = UInt32(positions.count)
            positions += [SIMD3(a.x, a.y, half), SIMD3(b.x, b.y, half), SIMD3(a.x, a.y, -half), SIMD3(b.x, b.y, -half)]
            normals += [normal, normal, normal, normal]
            indices += [start, start + 2, start + 1, start + 1, start + 2, start + 3]
        }
    }

    /// Ear clipping; the outlines are small and counter-clockwise.
    private static func triangulate(_ polygon: [SIMD2<Float>]) -> [(UInt32, UInt32, UInt32)] {
        var remaining = Array(polygon.indices)
        var triangles: [(UInt32, UInt32, UInt32)] = []
        func cross(_ a: SIMD2<Float>, _ b: SIMD2<Float>, _ c: SIMD2<Float>) -> Float { (b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x) }
        var guardCount = polygon.count * polygon.count
        while remaining.count > 3, guardCount > 0 {
            guardCount -= 1
            var clipped = false
            for position in remaining.indices {
                let previous = remaining[(position + remaining.count - 1) % remaining.count], current = remaining[position], next = remaining[(position + 1) % remaining.count]
                let a = polygon[previous], b = polygon[current], c = polygon[next]
                guard cross(a, b, c) > 0 else { continue }
                let containsOther = remaining.contains { index in
                    guard index != previous, index != current, index != next else { return false }
                    let p = polygon[index]
                    return cross(a, b, p) >= 0 && cross(b, c, p) >= 0 && cross(c, a, p) >= 0
                }
                guard !containsOther else { continue }
                triangles.append((UInt32(previous), UInt32(current), UInt32(next)))
                remaining.remove(at: position)
                clipped = true
                break
            }
            if !clipped { break }
        }
        if remaining.count >= 3 {
            for index in 1..<(remaining.count - 1) { triangles.append((UInt32(remaining[0]), UInt32(remaining[index]), UInt32(remaining[index + 1]))) }
        }
        return triangles
    }

    func geometry() -> SCNGeometry {
        let positionVectors = positions.map { SCNVector3($0.x, $0.y, $0.z) }
        let normalVectors = normals.map { SCNVector3($0.x, $0.y, $0.z) }
        var sources = [SCNGeometrySource(vertices: positionVectors), SCNGeometrySource(normals: normalVectors)]
        if !uvs.isEmpty { sources.append(SCNGeometrySource(textureCoordinates: uvs.map { CGPoint(x: CGFloat($0.x), y: CGFloat($0.y)) })) }
        return SCNGeometry(sources: sources,
                           elements: [SCNGeometryElement(indices: indices, primitiveType: .triangles)])
    }
}

// MARK: - Scene

enum WhiteboardModelScene {
    static let palette: [String: String] = [
        "red": "#D9534A", "rose": "#E88A80", "blue": "#4A7FC9", "sky": "#8CC5E8", "green": "#4E9A5A", "pcb": "#2E7D4F", "yellow": "#EFC94C",
        "gold": "#D9A93A", "orange": "#E58A2F", "rust": "#B5533C", "purple": "#8A6CD8", "cream": "#F2E6C9", "white": "#F4F4F2", "gray": "#9A9A96",
        "silver": "#C4C7CC", "steel": "#9BA6B2", "metal": "#8B8F96", "graphite": "#55585E", "dark": "#2F3136", "copper": "#C97B4A", "glass": "#8FC7E8"
    ]

    struct Built {
        let scene: SCNScene
        let camera: SCNNode
        let modelNode: SCNNode
        let partNodes: [String: SCNNode]
        let anchorNodes: [String: SCNNode]
        /// Which way each part flies in the exploded view.
        let explodeDirections: [String: SCNVector3]
    }

    /// Builds the scene, scaled to fit a sphere of radius 1 at the origin.
    static func build(_ spec: WhiteboardModelSpec) -> Built {
        var meshes: [(WhiteboardModelSpec.Part, WhiteboardMesh)] = []
        for part in spec.parts {
            var mesh = part.mesh ?? WhiteboardMesh()
            for shape in part.shapes { mesh.add(shape: shape) }
            if !mesh.positions.isEmpty { meshes.append((part, mesh)) }
        }
        var minimum = SIMD3<Float>(repeating: .infinity), maximum = SIMD3<Float>(repeating: -.infinity)
        for (_, mesh) in meshes {
            for position in mesh.positions { minimum = simd_min(minimum, position); maximum = simd_max(maximum, position) }
        }
        let center = (minimum + maximum) / 2
        let scale = 1 / max(simd_length(maximum - minimum) / 2, 0.0001)

        let scene = SCNScene()
        let modelNode = SCNNode()
        scene.rootNode.addChildNode(modelNode)
        var partNodes: [String: SCNNode] = [:], anchorNodes: [String: SCNNode] = [:], explodeDirections: [String: SCNVector3] = [:]
        for (part, var mesh) in meshes {
            mesh.positions = mesh.positions.map { ($0 - center) * scale }
            let centroid = mesh.positions.reduce(SIMD3<Float>.zero, +) / Float(mesh.positions.count)
            let geometry = mesh.geometry()
            let material = SCNMaterial()
            let hex = palette[part.color] ?? (part.color.hasPrefix("#") ? part.color : palette["gray"]!)
            material.diffuse.contents = NSColor(Color(hex: hex))
            material.lightingModel = .blinn
            material.specular.contents = NSColor(white: 0.32, alpha: 1)
            material.shininess = 0.35
            if let skin = part.skin {
                // A real picture: keep its true colors, with a soft sheen.
                material.diffuse.contents = skin
                material.diffuse.wrapS = .clamp
                material.diffuse.wrapT = .clamp
                material.diffuse.mipFilter = .linear
                material.specular.contents = NSColor(white: 0.16, alpha: 1)
            }
            material.isDoubleSided = true
            let node = SCNNode(geometry: geometry)
            node.name = part.id
            if part.isShell || part.color == "glass" {
                material.transparency = part.isShell ? 0.26 : 0.62
                material.writesToDepthBuffer = false
                node.renderingOrder = 10
            }
            geometry.materials = [material]
            modelNode.addChildNode(node)
            partNodes[part.id] = node

            let anchorPoint = part.anchor.map { ($0 - center) * scale } ?? centroid
            let anchor = SCNNode()
            anchor.simdPosition = anchorPoint
            node.addChildNode(anchor)
            anchorNodes[part.id] = anchor

            let length = simd_length(centroid)
            let direction = length > 0.02 ? centroid / length : SIMD3<Float>(0, 0, 0)
            explodeDirections[part.id] = SCNVector3(direction.x, direction.y, direction.z)
        }

        let camera = SCNNode()
        camera.camera = SCNCamera()
        camera.camera?.fieldOfView = 28
        camera.camera?.zNear = 0.1
        camera.camera?.zFar = 30
        let distance: Float = 1.05 / sin(14 * .pi / 180)
        let yaw = spec.yaw * .pi / 180, pitch = spec.pitch * .pi / 180
        camera.simdPosition = SIMD3(sin(-yaw) * cos(pitch) * distance, sin(pitch) * distance, cos(-yaw) * cos(pitch) * distance)
        camera.simdLook(at: .zero)
        scene.rootNode.addChildNode(camera)

        // The main light rides with the camera, so the side you're looking at is always lit.
        let key = SCNNode()
        key.light = SCNLight()
        key.light?.type = .directional
        key.light?.intensity = 800
        key.simdEulerAngles = SIMD3(-0.5, -0.35, 0)
        camera.addChildNode(key)
        let ambient = SCNNode()
        ambient.light = SCNLight()
        ambient.light?.type = .ambient
        ambient.light?.intensity = 680
        scene.rootNode.addChildNode(ambient)
        return Built(scene: scene, camera: camera, modelNode: modelNode, partNodes: partNodes, anchorNodes: anchorNodes, explodeDirections: explodeDirections)
    }
}

// MARK: - View

/// Keeps a model on screen: its scene, where each label's part is, and the
/// exploded and selected states.
@MainActor
final class WhiteboardModelController: NSObject, ObservableObject {
    struct Callout: Identifiable {
        let id: String
        let text: String
        var point: CGPoint
        var isBehind: Bool
    }

    @Published var callouts: [Callout] = []
    @Published var selectedPart: String?
    @Published var isExploded = false
    let built: WhiteboardModelScene.Built
    private let labelTexts: [(id: String, text: String)]
    private let startPosition: SCNVector3
    private let startOrientation: SCNQuaternion

    init(spec: WhiteboardModelSpec, labels: [String], isPersian: Bool) {
        built = WhiteboardModelScene.build(spec)
        labelTexts = spec.isFromPicture ? [] : spec.selectedParts(labels: labels).map { (id: $0.id, text: isPersian ? $0.persian : $0.english) }
        startPosition = built.camera.position
        startOrientation = built.camera.orientation
        super.init()
    }

    /// One short turn as the model arrives, then it stops and costs nothing.
    func playEntrance() {
        built.modelNode.eulerAngles.y = -0.7
        built.modelNode.opacity = 0
        let turn = SCNAction.rotateTo(x: 0, y: 0, z: 0, duration: 1.0, usesShortestUnitArc: true)
        turn.timingMode = .easeOut
        built.modelNode.runAction(.group([turn, .fadeIn(duration: 0.3)]))
    }

    func toggleExploded() {
        isExploded.toggle()
        for (id, node) in built.partNodes {
            let direction = built.explodeDirections[id] ?? SCNVector3(0, 0, 0)
            let distance: CGFloat = isExploded ? 0.34 : 0
            let move = SCNAction.move(to: SCNVector3(direction.x * distance, direction.y * distance, direction.z * distance), duration: 0.6)
            move.timingMode = .easeInEaseOut
            node.runAction(move)
        }
    }

    func resetView(in view: SCNView) {
        SCNTransaction.begin()
        SCNTransaction.animationDuration = 0.5
        view.pointOfView?.position = startPosition
        view.pointOfView?.orientation = startOrientation
        SCNTransaction.commit()
        if isExploded { toggleExploded() }
        select(nil)
    }

    func select(_ id: String?) {
        let next = id == selectedPart ? nil : id
        for (partID, node) in built.partNodes {
            node.geometry?.firstMaterial?.emission.contents = partID == next ? NSColor(white: 0.22, alpha: 1) : NSColor.black
        }
        selectedPart = next
    }

    /// Where the labelled parts are on screen, called whenever a frame is drawn.
    nonisolated func updateCallouts(renderer: SCNSceneRenderer, size: CGSize) {
        MainActor.assumeIsolated {
            let cameraPosition = renderer.pointOfView?.presentation.simdWorldPosition ?? .zero
            let toCamera = simd_normalize(cameraPosition)
            var updated: [Callout] = []
            var texts = labelTexts
            if let selectedPart, !texts.contains(where: { $0.id == selectedPart }), let part = built.partNodes[selectedPart] {
                texts.append((id: selectedPart, text: part.name ?? selectedPart))
            }
            for item in texts {
                guard let anchor = built.anchorNodes[item.id] else { continue }
                let world = anchor.presentation.simdWorldPosition
                let projected = renderer.projectPoint(SCNVector3(world.x, world.y, world.z))
                updated.append(Callout(id: item.id, text: item.text, point: CGPoint(x: CGFloat(projected.x), y: size.height - CGFloat(projected.y)),
                                       isBehind: simd_dot(world, toCamera) < -0.2))
            }
            callouts = updated
        }
    }
}

private final class WhiteboardSceneView: SCNView {
    override var mouseDownCanMoveWindow: Bool { false }
    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }
}

private struct WhiteboardSceneRepresentable: NSViewRepresentable {
    let controller: WhiteboardModelController
    let viewHolder: WhiteboardSceneViewHolder

    func makeCoordinator() -> Coordinator { Coordinator(controller: controller) }

    func makeNSView(context: Context) -> SCNView {
        let view = WhiteboardSceneView(frame: .zero, options: [SCNView.Option.preferLowPowerDevice.rawValue: true])
        view.scene = controller.built.scene
        view.pointOfView = controller.built.camera
        view.backgroundColor = .clear
        view.antialiasingMode = .multisampling4X
        view.rendersContinuously = false
        view.allowsCameraControl = true
        view.defaultCameraController.interactionMode = .orbitTurntable
        view.defaultCameraController.target = SCNVector3(0, 0, 0)
        view.defaultCameraController.inertiaEnabled = false
        view.delegate = context.coordinator
        view.addGestureRecognizer(NSClickGestureRecognizer(target: context.coordinator, action: #selector(Coordinator.didClick(_:))))
        viewHolder.view = view
        controller.playEntrance()
        return view
    }

    func updateNSView(_ view: SCNView, context: Context) {}

    static func dismantleNSView(_ view: SCNView, coordinator: Coordinator) {
        view.delegate = nil
        view.scene = nil
    }

    final class Coordinator: NSObject, SCNSceneRendererDelegate {
        let controller: WhiteboardModelController
        init(controller: WhiteboardModelController) { self.controller = controller }

        func renderer(_ renderer: SCNSceneRenderer, didRenderScene scene: SCNScene, atTime time: TimeInterval) {
            // Never wait on the main thread here: it may be waiting on this one.
            DispatchQueue.main.async { [controller, weak renderer] in
                guard let renderer, let view = renderer as? SCNView else { return }
                controller.updateCallouts(renderer: renderer, size: view.bounds.size)
            }
        }

        @MainActor @objc func didClick(_ gesture: NSClickGestureRecognizer) {
            guard let view = gesture.view as? SCNView else { return }
            let hit = view.hitTest(gesture.location(in: view), options: [SCNHitTestOption.ignoreHiddenNodes: true]).first
            controller.select(hit?.node.name)
        }
    }
}

@MainActor
private final class WhiteboardSceneViewHolder { weak var view: SCNView? }

struct WhiteboardModel3DView: View {
    @StateObject private var controller: WhiteboardModelController
    private let viewHolder = WhiteboardSceneViewHolder()
    let isPersian: Bool
    private let canExplode: Bool

    init(spec: WhiteboardModelSpec, labels: [String], isPersian: Bool) {
        canExplode = !spec.isFromPicture
        _controller = StateObject(wrappedValue: WhiteboardModelController(spec: spec, labels: labels, isPersian: isPersian))
        self.isPersian = isPersian
    }

    var body: some View {
        ZStack(alignment: .bottom) {
            WhiteboardSceneRepresentable(controller: controller, viewHolder: viewHolder)
            Canvas { context, size in
                WhiteboardModelLabels.draw(controller.callouts, selected: controller.selectedPart, size: size, context: &context)
            }
            .allowsHitTesting(false)
            HStack(spacing: 8) {
                if canExplode {
                    button(isPersian ? (controller.isExploded ? "جمع کن" : "باز کن") : (controller.isExploded ? "Assemble" : "Explode")) { controller.toggleExploded() }
                }
                button(isPersian ? "بازنشانی" : "Reset") { if let view = viewHolder.view { controller.resetView(in: view) } }
                Text(canExplode ? (isPersian ? "بکش تا بچرخه · روی قطعه کلیک کن" : "drag to rotate · click a part") : (isPersian ? "بکش تا بچرخه" : "drag to rotate"))
                    .font(WhiteboardInk.font(14, for: isPersian ? "ا" : "a"))
                    .foregroundColor(WhiteboardInk.gray)
            }
            .padding(.bottom, 4)
        }
    }

    private func button(_ title: String, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Text(title)
                .font(WhiteboardInk.font(14, for: title))
                .foregroundColor(WhiteboardInk.ink)
                .padding(.horizontal, 8)
                .padding(.vertical, 2)
                .background(RoundedRectangle(cornerRadius: 5).fill(WhiteboardInk.titleBar))
                .overlay(RoundedRectangle(cornerRadius: 5).stroke(WhiteboardInk.ink.opacity(0.3), lineWidth: 0.8))
        }
        .buttonStyle(.plain)
    }
}

/// Labels in the two margins, each with a line to its part. A part that has
/// turned to the far side of the model keeps a faint label.
enum WhiteboardModelLabels {
    static func draw(_ callouts: [WhiteboardModelController.Callout], selected: String?, size: CGSize, context: inout GraphicsContext) {
        guard !callouts.isEmpty else { return }
        let spacing: CGFloat = 23, top: CGFloat = 12, bottom = size.height - 34
        let midX = size.width / 2
        var left = callouts.filter { $0.point.x < midX }.sorted { $0.point.y < $1.point.y }
        var right = callouts.filter { $0.point.x >= midX }.sorted { $0.point.y < $1.point.y }
        let maximum = max(1, Int((bottom - top) / spacing))
        while left.count > maximum || left.count > right.count + 3 { right.append(left.removeLast()) }
        while right.count > maximum || right.count > left.count + 3 { left.append(right.removeLast()) }
        for (isLeft, side) in [(true, left.sorted { $0.point.y < $1.point.y }), (false, right.sorted { $0.point.y < $1.point.y })] {
            var positions = side.map { max(top, min(bottom, $0.point.y)) }
            for index in positions.indices.dropFirst() where positions[index] < positions[index - 1] + spacing {
                positions[index] = positions[index - 1] + spacing
            }
            if let last = positions.last, last > bottom {
                positions[positions.count - 1] = bottom
                for index in positions.indices.dropLast().reversed() where positions[index] > positions[index + 1] - spacing {
                    positions[index] = positions[index + 1] - spacing
                }
            }
            for (index, callout) in side.enumerated() {
                let opacity = callout.isBehind && callout.id != selected ? 0.4 : 1.0
                let isSelected = callout.id == selected
                let textColor = isSelected ? Color(hex: "#C24E3A") : WhiteboardInk.ink
                let resolved = context.resolve(Text(callout.text).font(WhiteboardInk.font(callout.text.count > 16 ? 14 : 16, for: callout.text)).foregroundColor(textColor))
                let textSize = resolved.measure(in: CGSize(width: size.width * 0.3, height: 24))
                let y = positions[index]
                let edgeX = isLeft ? textSize.width + 6 : size.width - textSize.width - 6
                var line = Path()
                line.move(to: CGPoint(x: edgeX, y: y))
                line.addLine(to: callout.point)
                var layer = context
                layer.opacity = opacity
                layer.stroke(line, with: .color(WhiteboardInk.ink.opacity(0.6)), style: StrokeStyle(lineWidth: 1, lineCap: .round))
                layer.fill(Path(ellipseIn: CGRect(x: callout.point.x - 2.5, y: callout.point.y - 2.5, width: 5, height: 5)), with: .color(textColor))
                let pill = CGRect(x: isLeft ? 0 : size.width - textSize.width - 6, y: y - textSize.height / 2, width: textSize.width + 6, height: textSize.height)
                layer.fill(Path(roundedRect: pill, cornerRadius: 3), with: .color(WhiteboardInk.paper.opacity(0.85)))
                layer.draw(resolved, at: CGPoint(x: isLeft ? 3 : size.width - 3, y: y), anchor: isLeft ? .leading : .trailing)
            }
        }
    }
}

//
//  BBComposerTextEditor.swift
//  BB
//
//  The message box. A native NSTextView instead of a SwiftUI TextField so
//  Persian works properly: each line picks its own direction (فارسی lines
//  run right-to-left, English lines left-to-right, mixed text stays in
//  order), the caret moves correctly, and Persian letters render in
//  Vazirmatn. Enter sends, Shift+Enter adds a new line.
//

import AppKit
import SwiftUI

struct BBComposerTextEditor: NSViewRepresentable {
    @Binding var text: String
    @Binding var measuredHeight: CGFloat
    var onSubmit: () -> Void

    static let minimumHeight: CGFloat = 22
    static let maximumHeight: CGFloat = 120

    func makeCoordinator() -> Coordinator {
        Coordinator(parent: self)
    }

    func makeNSView(context: Context) -> NSScrollView {
        let scrollView = NSTextView.scrollableTextView()
        scrollView.drawsBackground = false
        scrollView.hasVerticalScroller = false
        scrollView.borderType = .noBorder

        guard let textView = scrollView.documentView as? NSTextView else { return scrollView }
        textView.delegate = context.coordinator
        textView.isRichText = false
        textView.importsGraphics = false
        textView.allowsUndo = true
        textView.drawsBackground = false
        textView.isAutomaticQuoteSubstitutionEnabled = false
        textView.isAutomaticDashSubstitutionEnabled = false
        textView.textContainerInset = NSSize(width: 0, height: 2)
        textView.textContainer?.lineFragmentPadding = 2
        textView.font = BBFonts.nsFont(size: 14)
        textView.textColor = .labelColor
        textView.insertionPointColor = .labelColor

        // Natural direction + alignment per paragraph = correct RTL/LTR mixing.
        let paragraphStyle = NSMutableParagraphStyle()
        paragraphStyle.baseWritingDirection = .natural
        paragraphStyle.alignment = .natural
        paragraphStyle.lineSpacing = 2
        textView.defaultParagraphStyle = paragraphStyle
        textView.typingAttributes = [
            .font: BBFonts.nsFont(size: 14),
            .foregroundColor: NSColor.labelColor,
            .paragraphStyle: paragraphStyle
        ]
        textView.string = text
        context.coordinator.textView = textView
        return scrollView
    }

    func updateNSView(_ scrollView: NSScrollView, context: Context) {
        context.coordinator.parent = self
        guard let textView = scrollView.documentView as? NSTextView else { return }
        if textView.string != text {
            textView.string = text
            context.coordinator.updateMeasuredHeight()
        }
    }

    final class Coordinator: NSObject, NSTextViewDelegate {
        var parent: BBComposerTextEditor
        weak var textView: NSTextView?

        init(parent: BBComposerTextEditor) {
            self.parent = parent
        }

        func textDidChange(_ notification: Notification) {
            guard let textView else { return }
            parent.text = textView.string
            updateMeasuredHeight()
        }

        /// Enter sends; Shift+Enter (or Option+Enter) inserts a new line.
        func textView(_ textView: NSTextView, doCommandBy commandSelector: Selector) -> Bool {
            guard commandSelector == #selector(NSResponder.insertNewline(_:)) else { return false }
            let modifierFlags = NSApp.currentEvent?.modifierFlags ?? []
            if modifierFlags.contains(.shift) || modifierFlags.contains(.option) {
                textView.insertNewlineIgnoringFieldEditor(nil)
                return true
            }
            // Don't send while an input method (e.g. a Persian keyboard with
            // composition) still has marked text.
            if textView.hasMarkedText() { return false }
            parent.onSubmit()
            return true
        }

        func updateMeasuredHeight() {
            guard let textView, let layoutManager = textView.layoutManager, let textContainer = textView.textContainer else { return }
            layoutManager.ensureLayout(for: textContainer)
            let usedHeight = layoutManager.usedRect(for: textContainer).height + textView.textContainerInset.height * 2
            let clampedHeight = min(BBComposerTextEditor.maximumHeight, max(BBComposerTextEditor.minimumHeight, ceil(usedHeight)))
            if abs(clampedHeight - parent.measuredHeight) > 0.5 {
                DispatchQueue.main.async { self.parent.measuredHeight = clampedHeight }
            }
        }
    }
}

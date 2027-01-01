import PhotosUI
import QuickLook
import SwiftUI
import UniformTypeIdentifiers

/// All there is to know of one payment. Changes count at once, so there is no Save.
struct PaymentDetails: View {
    @Environment(Ledger.self) private var ledger
    @State private var extra: PaymentExtra?
    @State private var note = ""
    @State private var dialog: PaymentDialog?
    @State private var shown: URL?
    @State private var isChoosingPhoto = false
    @State private var isChoosingFile = false
    @State private var photo: PhotosPickerItem?
    @State private var editor = UUID()
    @FocusState private var isWriting: Bool
    let payment: Payment
    let done: () -> Void

    var body: some View {
        Form {
            head
            Group {
            // Once the name is known, the app stops asking about it.
            if payment.asks == "payingBack", let partner = ledger.state.partner {
                Section { Button("Always paying back for this name") { Task { await ledger.answer(payment.id, isPayingBack: true, isAlways: true) } } } footer: {
                    Text("Money between you and \(payment.second.isEmpty ? payment.title : payment.second) then counts as you and \(partner) paying each other back, without a question.")
                }
            }
            filing
            if !payment.why.isEmpty { Section("Why it is filed like this") { Text(payment.why).foregroundStyle(.secondary) } }
            if let extra {
                notes(extra)
                Section("This payment") { actions(extra) }
                if !extra.bankLine.isEmpty || extra.bankText != nil { bankLine(extra) }
            }
            }
            .listRowBackground(Color.card)
        }
        .formStyle(.grouped).besideList()
        .task(id: ledger.version) { await load() }
        .onChange(of: isWriting) { if !isWriting { saveNote() } }
        .onDisappear { saveNote(); ledger.unsaved.remove(editor) }
        // Data that another device replaces waits until the note is saved.
        .onChange(of: hasNewNote) { if hasNewNote { ledger.unsaved.insert(editor) } else { ledger.unsaved.remove(editor) } }
        .paymentDialogs($dialog)
        .quickLookPreview($shown)
        .photosPicker(isPresented: $isChoosingPhoto, selection: $photo, matching: .images)
        .onChange(of: photo) { Task { await addPhoto() } }
        .fileImporter(isPresented: $isChoosingFile, allowedContentTypes: Self.kinds) { result in
            if case .success(let url) = result { Task { await add(url) } }
        }
    }

    private var head: some View {
        Section {
            VStack(alignment: .leading, spacing: 4) {
                HStack(alignment: .firstTextBaseline) {
                    Text(payment.title).font(.title3.bold())
                    Spacer()
                    // Not in a toolbar: beside the list, that would be the page's own.
                    Button("Close", systemImage: "xmark", action: done).labelStyle(.iconOnly).buttonStyle(.borderless).foregroundStyle(Color.secondary).keyboardShortcut(.cancelAction)
                }
                if !payment.second.isEmpty { Text(payment.second).foregroundStyle(.secondary) }
                Text(Words.amount(payment.all, payment.currency, signed: true)).font(.title2.bold()).monospacedDigit().foregroundStyle(payment.all.hasPrefix("-") ? Color.primary : .moneyIn)
                Text("\(Words.longDay(payment.date)), \(payment.account)").font(.subheadline).foregroundStyle(.secondary)
            }
            .listRowBackground(Color.clear).listRowInsets(EdgeInsets(top: 0, leading: 16, bottom: 0, trailing: 16))
        }
    }

    private var filing: some View {
        Section {
            if payment.isPayingBack || payment.lines > 0 {
                ForEach(Array((extra?.lines ?? []).enumerated()), id: \.offset) { _, line in
                    LabeledContent(line.group.isEmpty ? line.name : "\(line.group) › \(line.name)") { Text(Words.amount(line.amount, payment.currency)).monospacedDigit() }
                }
                if payment.isPayingBack { Text("Paying back") }
            } else {
                CategoryButton(payment: payment, choice: payment.categoryId.map { CategoryChoice(id: $0, group: payment.group, name: payment.category, icon: payment.icon, strength: 0) }) { choice in
                    Task { await ledger.file(payment, as: choice.id) }
                }
            }
            if payment.hasTag, payment.asks == nil {
                Picker("Tag", selection: Binding { payment.tag ?? "" } set: { tag in Task { await ledger.tag(payment, tag) } }) {
                    ForEach(ledger.state.tags) { Text($0.name).tag($0.id) }
                }
                .pickerStyle(.segmented).labelsHidden()
            }
            if let extra, extra.canBeInEvent {
                LabeledContent("Event") {
                    Menu(payment.event ?? "None") { EventChoices(ids: [payment.id], isIn: payment.event != nil, selected: extra.eventId, dialog: $dialog) }.fixedSize()
                }
            }
        } footer: {
            if let part = payment.allOfPartner, let partner = ledger.state.partner {
                Text(payment.tag == "partner" ? "\(partner) owes you all of it, \(Words.amount(part, payment.currency))." : "\(partner)’s share is \(Words.amount(part, payment.currency)).")
            }
        }
    }

    private func notes(_ extra: PaymentExtra) -> some View {
        Section("Note and receipts") {
            TextField("Note", text: $note, prompt: Text("Add a note"), axis: .vertical).labelsHidden().lineLimit(2...8).focused($isWriting)
            ForEach(extra.files) { file in
                Button { Task { shown = await ledger.copy(of: file, in: payment) } } label: {
                    HStack {
                        Label(file.name, systemImage: "paperclip").lineLimit(1)
                        Spacer()
                        Text(file.isHere ? Int64(file.size).formatted(.byteCount(style: .file)) : "Not here yet").foregroundStyle(.secondary)
                    }
                }
                .disabled(!file.isHere)
                .contextMenu { Button("Remove", systemImage: "trash", role: .destructive) { Task { await ledger.remove(file, from: payment) } } }
                .swipeActions { Button("Remove", systemImage: "trash", role: .destructive) { Task { await ledger.remove(file, from: payment) } } }
            }
            Menu("Add a photo or file", systemImage: "camera") {
                Button("Photo library", systemImage: "photo") { isChoosingPhoto = true }
                Button("Files", systemImage: "folder") { isChoosingFile = true }
            }
        }
    }

    @ViewBuilder private func actions(_ extra: PaymentExtra) -> some View {
        Button(payment.lines > 0 ? "Change split…" : "Split…", systemImage: "arrow.branch") { dialog = .split(payment) }.disabled(!extra.canSplit)
        RegularButton(payment: payment, dialog: $dialog)
        if payment.toAccount == nil, !payment.isPayingBack { Button("Make a rule from this…", systemImage: "arrow.triangle.branch") { ledger.open(.ruleFrom(payment: payment.id), on: .rules) } }
        if extra.isByHand {
            Button("Change…", systemImage: "pencil") { dialog = .change(payment) }
            Button("Delete", systemImage: "trash", role: .destructive) {
                done()
                Task { await ledger.delete(payment) }
            }
        } else {
            Button("Leave out", systemImage: "eye.slash") {
                done()
                Task { await ledger.leaveOut(payment) }
            }
        }
    }

    private func bankLine(_ extra: PaymentExtra) -> some View {
        Section {
            DisclosureGroup("The bank’s own line") {
                ForEach(Array(extra.bankLine.enumerated()), id: \.offset) { _, field in
                    VStack(alignment: .leading, spacing: 2) {
                        Text(field.name).font(.caption).foregroundStyle(.secondary)
                        Text(field.value.isEmpty ? "–" : field.value).textSelection(.enabled)
                    }
                }
                if let text = extra.bankText { Text(text).font(.caption.monospaced()).textSelection(.enabled) }
            }
        }
    }

    private func load() async {
        let found = await ledger.extra(of: payment)
        // Something that is being typed isn't replaced.
        if !isWriting { note = found?.note ?? "" }
        extra = found
    }

    private var hasNewNote: Bool { extra.map { note.trimmingCharacters(in: .whitespacesAndNewlines) != $0.note ?? "" } ?? false }

    private func saveNote() {
        guard hasNewNote else { return }
        Task { await ledger.note(payment, note) }
    }

    // MARK: Files

    // The kinds that the C# code takes: those that are only looked at.
    private static let kinds = [UTType.pdf, .jpeg, .png, .heic, .webP, .gif, .tiff, .bmp, .plainText] + ["docx", "xlsx"].compactMap { UTType(filenameExtension: $0) }

    private func add(_ url: URL) async {
        let isScoped = url.startAccessingSecurityScopedResource()
        defer { if isScoped { url.stopAccessingSecurityScopedResource() } }
        await ledger.add(file: url, to: payment)
    }

    private func addPhoto() async {
        guard let photo else { return }
        self.photo = nil
        let generation = await Core.shared.generation
        guard let data = try? await photo.loadTransferable(type: Data.self) else { return }
        let kind = photo.supportedContentTypes.first { Self.kinds.contains($0) }?.preferredFilenameExtension ?? "jpg"
        let copy = Folders.copies.appending(path: "Photo.\(kind)")
        do {
            try FileManager.default.createDirectory(at: Folders.copies, withIntermediateDirectories: true)
            try data.write(to: copy)
            await Core.$begunFor.withValue(generation) { await ledger.add(file: copy, to: payment) }
            try FileManager.default.removeItem(at: copy)
        } catch { ledger.error = error.localizedDescription }
    }
}

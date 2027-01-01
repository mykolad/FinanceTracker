import FoundationModels
import Foundation

/// Apple's own model on this device. It is a part of the system, so there is nothing to download, and what it is asked stays here.
enum AppleModel {
    enum Way: String, CaseIterable { case list, text }

    /// Why it can't be asked, or nil.
    static var whyNot: String? {
        switch SystemLanguageModel.default.availability {
        case .available: nil
        case .unavailable(.deviceNotEligible): "Apple Intelligence can’t be used on this \(Words.device). It may not support it, or not in your language or region."
        case .unavailable(.appleIntelligenceNotEnabled): "Turn on Apple Intelligence in the Settings app to get suggestions."
        case .unavailable(.modelNotReady): "Apple Intelligence isn’t ready yet. Your \(Words.device) may still be downloading it."
        case .unavailable: "Apple Intelligence isn’t available right now."
        }
    }

    /// The answer as the C# code reads it.
    /// - Parameter way: Held to the list of categories, which Apple always checks for unsafe content, or in the model's own words as on Windows, where that check is milder.
    @concurrent static func answer(instructions: String, prompt: String, choices: [String], way: Way) async throws -> String {
        // The same answer each time, and an end to one that goes on.
        let options = GenerationOptions(sampling: .greedy, maximumResponseTokens: 200)
        switch way {
        case .text:
            let model = SystemLanguageModel(useCase: .general, guardrails: .permissiveContentTransformations)
            return try await LanguageModelSession(model: model, instructions: instructions).respond(to: prompt, options: options).content
        case .list:
            let category = DynamicGenerationSchema(name: "Category", anyOf: choices + ["Unknown"])
            let answer = DynamicGenerationSchema(name: "Answer", properties: [
                .init(name: "about", description: "What the merchant is, at most 6 words", schema: DynamicGenerationSchema(type: String.self)),
                .init(name: "category", schema: category),
            ])
            // The instructions have the list already.
            let said = try await LanguageModelSession(instructions: instructions)
                .respond(to: prompt, schema: GenerationSchema(root: answer, dependencies: []), includeSchemaInPrompt: false, options: options).content
            let about = try said.value(String.self, forProperty: "about").filter { !"{}".contains($0) }
            let parts = ["about": about, "category": try said.value(String.self, forProperty: "category")]
            return String(decoding: try JSONEncoder().encode(parts), as: UTF8.self)
        }
    }

    enum Trouble { case tooLong, busy, noAnswer, other }

    /// By the name of the error alone, as system 27 has another type for them than 26.
    static func trouble(_ error: any Error) -> Trouble {
        switch name(of: error) {
        case "exceededContextWindowSize", "contextSizeExceeded": .tooLong
        case "rateLimited", "concurrentRequests": .busy
        case "guardrailViolation", "refusal", "unsupportedLanguageOrLocale", "decodingFailure": .noAnswer
        default: .other
        }
    }

    /// Never its message, which can hold what was asked.
    static func name(of error: any Error) -> String { Mirror(reflecting: error).children.first?.label ?? String(describing: type(of: error)) }
}

# receipt-extraction Specification

## Purpose

Describes how an uploaded receipt photo gets read by a vision model: which configured providers are asked and in
what order, what makes the next one take over, and what the receipt shows when none of them could read it.

## Requirements

### Requirement: Providers are asked in their configured order
The app SHALL send a receipt to the first configured model provider, and to each following one only after those
before it failed. Every extraction SHALL start from the first provider, whatever happened to earlier receipts. The
receipt SHALL record the model whose output was used.

#### Scenario: First provider reads the receipt
- **WHEN** a receipt is extracted and the first provider answers with usable output
- **THEN** the receipt holds that output and its model, and no other provider receives the photo

#### Scenario: Next receipt after a fallback
- **WHEN** the first provider failed for one receipt and another receipt is extracted
- **THEN** the first provider is asked again for the new receipt

#### Scenario: One provider configured
- **WHEN** only one provider is configured and it fails
- **THEN** no other provider is asked, and the receipt ends as it does when none could read it

### Requirement: A failed request moves on to the next provider
When a provider answers with any error status, can't be reached, doesn't answer within its own timeout, or sends a
response that can't be read, the app SHALL ask the next provider. It SHALL log a warning that names the provider and
says why it failed.

#### Scenario: Quota used up
- **WHEN** the first provider answers 429
- **THEN** the next provider reads the receipt, and the log names the first provider and the status

#### Scenario: Request rejected
- **WHEN** the first provider answers 400, 401 or 500
- **THEN** the next provider reads the receipt

#### Scenario: No answer
- **WHEN** the first provider doesn't answer within its configured timeout
- **THEN** the next provider reads the receipt

#### Scenario: App shuts down
- **WHEN** the app stops while a provider is reading a receipt
- **THEN** no other provider is asked, and the receipt is read again after the next start

### Requirement: Unusable output moves on to the next provider
When a provider's output holds no receipt lines, or was cut off at the output token limit, the app SHALL ask the
next provider, and log a warning that names the provider and says why.

#### Scenario: No receipt lines
- **WHEN** the first provider's output holds no receipt lines and the next one's does
- **THEN** the receipt holds the next provider's output

#### Scenario: Output cut off
- **WHEN** the first provider's output was cut off and the next one's is complete
- **THEN** the receipt holds the next provider's output

### Requirement: Totals that don't add up don't move on
The app SHALL use complete output that holds receipt lines whether or not its totals add up. Such a receipt SHALL
become `NeedsReview` when a check fails.

#### Scenario: Lines don't match the subtotal
- **WHEN** the first provider's output is complete and its lines don't add up to the subtotal
- **THEN** the receipt becomes `NeedsReview` with that output, and no other provider is asked

### Requirement: The best answer is kept when no provider gives usable output
When no provider gives usable output but at least one answered, the app SHALL keep the first cut-off output that
holds receipt lines, as `NeedsReview` with a message that it was cut off. Without one, the receipt SHALL become
`Failed` with a message that the output held no receipt lines.

#### Scenario: Cut off, then unavailable
- **WHEN** the first provider's output was cut off after some lines and the next provider can't be reached
- **THEN** the receipt becomes `NeedsReview` with the lines that were read

#### Scenario: No lines, then unavailable
- **WHEN** the first provider's output holds no receipt lines and the next provider can't be reached
- **THEN** the receipt becomes `Failed`, saying the output held no receipt lines

### Requirement: A receipt no provider answered for fails with a plain message
When every provider's request failed, the receipt SHALL become `Failed` with a message that it couldn't be read and
can be extracted again. The message SHALL NOT contain a provider's name, URL, status or error text.

#### Scenario: All providers fail
- **WHEN** the first provider answers 429 and the next one can't be reached
- **THEN** the receipt becomes `Failed` with the plain message, and the log holds each provider's reason

#### Scenario: Extracting again
- **WHEN** a receipt failed this way, a provider is available again and extraction is run again
- **THEN** the receipt is read

### Requirement: An unreachable provider is given up on quickly
The app SHALL give up on a provider when no connection is made within 10 seconds, whatever its request timeout is.

#### Scenario: Machine switched off
- **WHEN** the first provider's host doesn't respond to the connection attempt and its timeout is 10 minutes
- **THEN** the next provider is asked after about 10 seconds

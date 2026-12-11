# Selected verbatim from features/05-restructure-and-undo.feature.
@editor @structure @integrity
Feature: Selected restructuring behaviours

  Background:
    Given a project with a root manuscript named "Manuscript"

  Scenario: Moving a scene to a different parent preserves its contents
    Given "Manuscript" contains the following content in order:
      | kind  | title       | text |
      | scene | Chapter One |      |
      | scene | Chapter Two |      |
    And "Chapter One" contains a child scene "Encounter"
    And "Encounter" contains the prose "The meeting took place."
    When I move "Encounter" into "Chapter Two" using the manuscript tree
    Then "Encounter" should be a child of "Chapter Two"
    And "Encounter" should own the prose "The meeting took place."
    And "Chapter One" should not contain a child scene "Encounter"
    And the project structure should remain valid

  Scenario: Undoing scene extraction restores the original structure
    Given "Manuscript" contains the prose "First. Second. Third."
    And I open "Manuscript" in the editor
    And I select the text "Second."
    When I create a child scene named "Middle" from the selection
    And I undo
    Then "Manuscript" should contain exactly 0 child scenes
    And "Manuscript" should own the prose "First. Second. Third."

  Scenario: Redoing scene extraction restores the same structure
    Given "Manuscript" contains the prose "First. Second. Third."
    And I open "Manuscript" in the editor
    And I select the text "Second."
    When I create a child scene named "Middle" from the selection
    And I undo
    And I redo
    Then "Middle" should be a child of "Manuscript"
    And "Middle" should own the prose "Second."
    And the assembled manuscript prose should be unchanged
